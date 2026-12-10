using System.Text;
using Chummer.Application.Content;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class RetainedCharacterRuleSourceInputsCanonicalEncodingTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Streamed_comparison_preserves_canonical_export_bytes(bool portable)
    {
        var left = Inputs(character: "<character><name>Zoë 東京 😀</name></character>");
        var right = Inputs(character: "<character><name>Zoë 東京 😀</name></character>");
        if (portable) { left = left.ToPortable(); right = right.ToPortable(); }
        byte[] expected = left.Export();
        CollectionAssert.AreEqual(expected, right.Export());

        left.VerifyCanonicalEncoding(right);
        right.VerifyCanonicalEncoding(left);

        CollectionAssert.AreEqual(expected, left.Export());
        CollectionAssert.AreEqual(expected, right.Export());
        var restored = RetainedCharacterRuleSourceInputs.Import(expected,
            RetainedCharacterRuleSourceInputs.Digest(expected));
        restored.VerifyCanonicalEncoding(left);
        CollectionAssert.AreEqual(expected, restored.Export());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Streamed_comparison_rejects_source_and_metadata_differences_in_both_directions(bool portable)
    {
        var original = Inputs();
        RetainedCharacterRuleSourceInputs[] different =
        [
            Inputs(payload: Encoding.UTF8.GetBytes("date")), // Equal-length source mutation.
            Inputs(payload: Encoding.UTF8.GetBytes("dat")),
            Inputs(payload: Encoding.UTF8.GetBytes("data!")),
            Inputs(character: "<character><name>changed</name></character>"),
            Inputs(policy: "Policy"),
            Inputs(profile: "Profile"),
            Inputs(fileName: "other.txt"),
            Inputs(inventoryExists: false),
            Inputs(selected: true)
        ];
        if (portable)
        {
            original = original.ToPortable();
            different = different.Select(inputs => inputs.ToPortable()).ToArray();
        }
        byte[] expected = original.Export();
        foreach (var changed in different)
        {
            Assert.IsFalse(expected.AsSpan().SequenceEqual(changed.Export()));
            Assert.ThrowsExactly<InvalidOperationException>(() => original.VerifyCanonicalEncoding(changed));
            Assert.ThrowsExactly<InvalidOperationException>(() => changed.VerifyCanonicalEncoding(original));
        }
        CollectionAssert.AreEqual(expected, original.Export());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Comparing_large_inputs_allocates_one_archive_not_two(bool portable)
    {
        byte[] payload = new byte[4 * 1024 * 1024];
        Array.Fill(payload, (byte)'a');
        var left = Inputs(payload);
        var right = Inputs(payload);
        if (portable) { left = left.ToPortable(); right = right.ToPortable(); }
        int archiveLength = left.Export().Length;
        left.VerifyCanonicalEncoding(right); // Warm the exact path outside the measured interval.

        long start = GC.GetAllocatedBytesForCurrentThread();
        left.VerifyCanonicalEncoding(right);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;

        // The source buffers and archive-size probe predate the interval. Allow
        // generous small-writer/metadata overhead, but not a second 4 MiB archive.
        Assert.IsTrue(allocated < archiveLength + 512 * 1024L,
            $"Canonical comparison allocated {allocated} bytes for a {archiveLength}-byte archive.");
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void Restored_comparison_and_capture_transfer_allocate_no_archive(bool portable, bool nativePreparation)
    {
        byte[] payload = new byte[4 * 1024 * 1024];
        Array.Fill(payload, (byte)'a');
        var observed = Inputs(payload, recipe: RetainedCharacterRuleSourceInputs.EssenceDependencyRecipe1244);
        if (portable) observed = observed.ToPortable();
        byte[] encoded = observed.Export();
        string digest = RetainedCharacterRuleSourceInputs.Digest(encoded);
        using var preparation = nativePreparation
            ? RetainedCharacterRuleSourceInputs.BeginNativePlayInputPreparation(() => true) : null;

        // First import misses; the second hits the bounded native preparation
        // when enabled. Every import must own its comparison target independently.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            byte[] caller = encoded.ToArray();
            var restored = RetainedCharacterRuleSourceInputs.Import(caller, digest, retainCanonicalEncoding: true);
            Array.Fill(caller, (byte)0);
            restored.VerifyCanonicalEncoding(observed); // Warm the writer.
            long start = GC.GetAllocatedBytesForCurrentThread();
            restored.VerifyCanonicalEncoding(observed);
            byte[] owned = restored.TakeOwnedCanonicalEncoding();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;

            // The former expected.Export() alone allocates >4 MiB here. The
            // persisted-capture transfer must not allocate another archive either.
            Assert.IsTrue(allocated < 512 * 1024L,
                $"Restore comparison/transfer allocated {allocated} bytes for a {encoded.Length}-byte archive.");
            CollectionAssert.AreEqual(encoded, owned);
            CollectionAssert.AreEqual(encoded, restored.Export());
        }
    }

    [TestMethod]
    public void Prepared_clone_compares_exact_bytes_and_transfers_one_owned_encoding()
    {
        byte[] payload = new byte[4 * 1024 * 1024];
        Array.Fill(payload, (byte)'a');
        var observed = Inputs(payload).ToPortable();
        byte[] encoded = observed.Export();
        var imported = RetainedCharacterRuleSourceInputs.Import(encoded, RetainedCharacterRuleSourceInputs.Digest(encoded),
            retainCanonicalEncoding: true);
        using var xml = new RetainedCharacterRuleSourceInputs.PreparedXmlScope4505();
        var clone = imported.DetachForPreparedImport(xml);
        imported.RetireOwnedOperationBytes3287();
        Assert.IsTrue(clone.MatchesCanonicalEncoding(encoded));
        byte[] changed = encoded.ToArray();
        changed[^1] ^= 1;
        Assert.IsFalse(clone.MatchesCanonicalEncoding(changed));
        Assert.IsFalse(clone.MatchesCanonicalEncoding(encoded.AsSpan(0, encoded.Length - 1)));
        Assert.IsFalse(clone.MatchesCanonicalEncoding([.. encoded, 0]));

        clone.VerifyCanonicalEncoding(observed);
        long start = GC.GetAllocatedBytesForCurrentThread();
        clone.VerifyCanonicalEncoding(observed);
        byte[] owned = clone.TakeOwnedCanonicalEncoding();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.IsTrue(allocated < 512 * 1024L,
            $"Prepared comparison/transfer allocated {allocated} bytes for a {encoded.Length}-byte archive.");
        CollectionAssert.AreEqual(encoded, owned);
        Assert.IsTrue(clone.MatchesCanonicalEncoding(encoded));
        clone.RetireOwnedOperationBytes3287();
        Assert.IsFalse(clone.MatchesCanonicalEncoding(encoded));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Verified_archive_still_rejects_reobserved_source_and_metadata_changes(bool portable)
    {
        const string recipe = RetainedCharacterRuleSourceInputs.EssenceDependencyRecipe1244;
        var original = Inputs(recipe: recipe);
        RetainedCharacterRuleSourceInputs[] different =
        [
            Inputs(payload: Encoding.UTF8.GetBytes("date"), recipe: recipe),
            Inputs(payload: Encoding.UTF8.GetBytes("dat"), recipe: recipe),
            Inputs(payload: Encoding.UTF8.GetBytes("data!"), recipe: recipe),
            Inputs(character: "<character><name>changed</name></character>", recipe: recipe),
            Inputs(policy: "Policy", recipe: recipe),
            Inputs(profile: "Profile", recipe: recipe),
            Inputs(fileName: "other.txt", recipe: recipe),
            Inputs(inventoryExists: false, recipe: recipe),
            Inputs(selected: true, recipe: recipe)
        ];
        if (portable)
        {
            original = original.ToPortable();
            different = different.Select(inputs => inputs.ToPortable()).ToArray();
        }
        byte[] encoded = original.Export();
        var restored = RetainedCharacterRuleSourceInputs.Import(encoded, RetainedCharacterRuleSourceInputs.Digest(encoded),
            retainCanonicalEncoding: true);
        foreach (var changed in different)
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => restored.VerifyCanonicalEncoding(changed));
            Assert.ThrowsExactly<InvalidOperationException>(() => changed.VerifyCanonicalEncoding(restored));
        }
        CollectionAssert.AreEqual(encoded, restored.TakeOwnedCanonicalEncoding());
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public void Noncanonical_order_is_only_reexported_for_historical_local_inputs(bool portable, bool modernRecipe)
    {
        string root = Path.Combine(Path.GetTempPath(), "chummer-canonical-order1257");
        string data = Path.Combine(root, "data");
        string first = Path.Combine(data, "a.txt"), second = Path.Combine(data, "b.txt");
        byte[] firstBytes = Encoding.UTF8.GetBytes("first"), secondBytes = Encoding.UTF8.GetBytes("second");
        var inputs = new RetainedCharacterRuleSourceInputs(new ContentOverlayCatalog(data, string.Empty, []),
            "<character />", "policy", "profile", [],
            new Dictionary<string, byte[]> { [first] = firstBytes, [second] = secondBytes },
            new Dictionary<string, bool> { [first] = true, [second] = true },
            [new(new(data, "*", SearchOption.TopDirectoryOnly, false), true, [first, second])],
            dependencyRecipe1244: modernRecipe ? RetainedCharacterRuleSourceInputs.EssenceDependencyRecipe1244
                : RetainedCharacterRuleSourceInputs.LegacyDependencyRecipe1244);
        if (portable) inputs = inputs.ToPortable();
        byte[] canonical = inputs.Export();

        // Find the two adjacent complete file records without reproducing the
        // archive header. The payload identifies a record, not another path use.
        int firstEnd = canonical.AsSpan().IndexOf(firstBytes) + firstBytes.Length;
        int secondEnd = canonical.AsSpan().IndexOf(secondBytes) + secondBytes.Length;
        int recordLength = secondEnd - firstEnd;
        int firstLength = recordLength - secondBytes.Length + firstBytes.Length;
        int start = firstEnd - firstLength;
        Assert.IsTrue(start > 0);
        byte[] reordered = canonical.ToArray();
        canonical.AsSpan(firstEnd, recordLength).CopyTo(reordered.AsSpan(start));
        canonical.AsSpan(start, firstLength).CopyTo(reordered.AsSpan(start + recordLength));
        Assert.IsFalse(canonical.AsSpan().SequenceEqual(reordered));
        string digest = RetainedCharacterRuleSourceInputs.Digest(reordered);
        if (portable || modernRecipe)
            Assert.ThrowsExactly<InvalidOperationException>(() => RetainedCharacterRuleSourceInputs.Import(
                reordered, digest, retainCanonicalEncoding: true));
        else
        {
            // V1 historically accepted this ordering, but its capture constructor
            // exported canonical bytes. Never adopt the noncanonical input buffer.
            var restored = RetainedCharacterRuleSourceInputs.Import(reordered, digest, retainCanonicalEncoding: true);
            CollectionAssert.AreEqual(canonical, restored.TakeOwnedCanonicalEncoding());
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Import_allocates_one_detached_archive_and_one_set_of_file_buffers(bool retainCanonicalEncoding)
    {
        byte[] payload = new byte[4 * 1024 * 1024];
        Array.Fill(payload, (byte)'a');
        var observed = Inputs(payload, recipe: RetainedCharacterRuleSourceInputs.EssenceDependencyRecipe1244);
        byte[] encoded = observed.Export();
        string digest = RetainedCharacterRuleSourceInputs.Digest(encoded);
        // No native preparation: both calls execute the actual reader/validating
        // constructor path. The source buffers and digest predate the interval.
        var warm = RetainedCharacterRuleSourceInputs.Import(encoded, digest,
            retainCanonicalEncoding: retainCanonicalEncoding);
        warm.RetireOwnedOperationBytes3287();

        long start = GC.GetAllocatedBytesForCurrentThread();
        var restored = RetainedCharacterRuleSourceInputs.Import(encoded, digest,
            retainCanonicalEncoding: retainCanonicalEncoding);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;

        // One detached archive plus ReadBytes' private file buffer, with generous
        // metadata/validation overhead. The old constructor adds another 4 MiB.
        long maximum = encoded.LongLength + payload.LongLength + 512 * 1024L;
        Assert.IsTrue(allocated < maximum,
            $"Import allocated {allocated} bytes for a {encoded.Length}-byte archive; limit {maximum}.");
        CollectionAssert.AreEqual(encoded, restored.Export());
        restored.VerifyCanonicalEncoding(observed);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Import_keeps_caller_output_and_preparation_buffers_detached(bool nativePreparation)
    {
        byte[] payload = Encoding.UTF8.GetBytes("data");
        var observed = Inputs(payload, recipe: RetainedCharacterRuleSourceInputs.EssenceDependencyRecipe1244);
        byte[] encoded = observed.Export();
        string digest = RetainedCharacterRuleSourceInputs.Digest(encoded);
        string path = Path.Combine(observed.Catalog.BaseDataPath, "source.txt");
        Array.Fill(payload, (byte)0); // Ordinary constructor must still copy caller bytes.
        CollectionAssert.AreEqual(encoded, observed.Export());

        using var preparation = nativePreparation
            ? RetainedCharacterRuleSourceInputs.BeginNativePlayInputPreparation(() => true) : null;
        byte[] caller = encoded.ToArray();
        var first = RetainedCharacterRuleSourceInputs.Import(caller, digest, retainCanonicalEncoding: true);
        var second = RetainedCharacterRuleSourceInputs.Import(caller, digest, retainCanonicalEncoding: true);
        using var xml = new RetainedCharacterRuleSourceInputs.PreparedXmlScope4505();
        var clone = first.DetachForPreparedImport(xml);
        Assert.AreNotSame(first, second);
        Array.Fill(caller, (byte)0);
        Array.Fill(first.ReadAllBytes(path), (byte)0);
        Array.Fill(first.Export(), (byte)0);
        Array.Fill(first.TakeOwnedCanonicalEncoding(), (byte)0);
        CollectionAssert.AreEqual(encoded, first.Export());

        // Retirement zeroes owned buffers; it must not affect another import,
        // a prepared clone, the native template or the external constructor.
        first.RetireOwnedOperationBytes3287();
        CollectionAssert.AreEqual(encoded, observed.Export());
        CollectionAssert.AreEqual(encoded, second.Export());
        CollectionAssert.AreEqual(encoded, clone.Export());
        clone.RetireOwnedOperationBytes3287();
        second.RetireOwnedOperationBytes3287();
        var third = RetainedCharacterRuleSourceInputs.Import(encoded, digest, retainCanonicalEncoding: true);
        preparation?.Dispose();
        CollectionAssert.AreEqual(encoded, third.Export());
        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes("data"), third.ReadAllBytes(path));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Import_checks_equal_length_altered_content_and_fresh_comparison(bool nativePreparation)
    {
        byte[] payload = Encoding.UTF8.GetBytes("payload-1327-data");
        var observed = Inputs(payload, recipe: RetainedCharacterRuleSourceInputs.EssenceDependencyRecipe1244);
        byte[] encoded = observed.Export();
        string digest = RetainedCharacterRuleSourceInputs.Digest(encoded);
        string path = Path.Combine(observed.Catalog.BaseDataPath, "source.txt");
        using var preparation = nativePreparation
            ? RetainedCharacterRuleSourceInputs.BeginNativePlayInputPreparation(() => true) : null;
        var original = RetainedCharacterRuleSourceInputs.Import(encoded, digest, retainCanonicalEncoding: true);
        byte[] changed = encoded.ToArray();
        int offset = changed.AsSpan().IndexOf(payload);
        Assert.IsTrue(offset >= 0);
        changed[offset + payload.Length - 1] = (byte)'e';
        Assert.AreEqual(encoded.Length, changed.Length);

        Assert.ThrowsExactly<InvalidOperationException>(() => RetainedCharacterRuleSourceInputs.Import(
            changed, digest, retainCanonicalEncoding: true));
        var altered = RetainedCharacterRuleSourceInputs.Import(changed,
            RetainedCharacterRuleSourceInputs.Digest(changed), retainCanonicalEncoding: true);
        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes("payload-1327-date"), altered.ReadAllBytes(path));
        CollectionAssert.AreEqual(changed, altered.Export());
        Assert.ThrowsExactly<InvalidOperationException>(() => altered.VerifyCanonicalEncoding(original));
        Assert.ThrowsExactly<InvalidOperationException>(() => original.VerifyCanonicalEncoding(altered));
        altered.RetireOwnedOperationBytes3287();
        var restored = RetainedCharacterRuleSourceInputs.Import(encoded, digest, retainCanonicalEncoding: true);
        CollectionAssert.AreEqual(payload, restored.ReadAllBytes(path));
        CollectionAssert.AreEqual(encoded, original.Export());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Import_owned_buffers_still_reject_malformed_or_overdepth_xml(bool excessiveDepth)
    {
        int depth = RetainedCharacterRuleSourceInputs.MaximumXmlDepth + 2;
        string xml = excessiveDepth
            ? string.Concat(Enumerable.Repeat("<a>", depth)) + string.Concat(Enumerable.Repeat("</a>", depth))
            : "<root><leaf></root>";
        // Build as text, then switch all three file/existence/inventory path
        // occurrences to XML without changing lengths or bypassing Import.
        byte[] encoded = Inputs(Encoding.UTF8.GetBytes(xml),
            recipe: RetainedCharacterRuleSourceInputs.EssenceDependencyRecipe1244).Export();
        int offset = 0, replacements = 0;
        while (encoded.AsSpan(offset).IndexOf("source.txt"u8) is int index && index >= 0)
        {
            offset += index;
            "source.xml"u8.CopyTo(encoded.AsSpan(offset));
            offset += "source.txt"u8.Length;
            replacements++;
        }
        Assert.AreEqual(3, replacements);
        string digest = RetainedCharacterRuleSourceInputs.Digest(encoded);
        if (excessiveDepth)
            Assert.ThrowsExactly<InvalidOperationException>(() => RetainedCharacterRuleSourceInputs.Import(encoded, digest));
        else
            Assert.ThrowsExactly<System.Xml.XmlException>(() => RetainedCharacterRuleSourceInputs.Import(encoded, digest));
    }

    private static RetainedCharacterRuleSourceInputs Inputs(byte[]? payload = null,
        string character = "<character />", string policy = "policy", string profile = "profile",
        string fileName = "source.txt", bool inventoryExists = true, bool selected = false,
        string recipe = RetainedCharacterRuleSourceInputs.LegacyDependencyRecipe1244)
    {
        // Virtual fixture paths: no filesystem, owner, provider or shared cache is used.
        string root = Path.Combine(Path.GetTempPath(), "chummer-canonical-memory1221");
        string data = Path.Combine(root, "data");
        string path = Path.Combine(data, fileName);
        return new RetainedCharacterRuleSourceInputs(new ContentOverlayCatalog(data, Path.Combine(root, "lang"), []),
            character, policy, profile,
            selected ? [new("source", data, "manifest", "1")] : [],
            new Dictionary<string, byte[]> { [path] = payload ?? Encoding.UTF8.GetBytes("data") },
            new Dictionary<string, bool> { [path] = true },
            [new(new(data, "*", SearchOption.TopDirectoryOnly, false), inventoryExists,
                inventoryExists ? [path] : [])], dependencyRecipe1244: recipe);
    }
}
