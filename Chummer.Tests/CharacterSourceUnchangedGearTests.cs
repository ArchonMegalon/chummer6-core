using System.Reflection;
using System.Xml.Linq;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterSourceUnchangedGearTests
{
    private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly Type Resolver = typeof(FileSystemCharacterSourceDataResolver);
    private static readonly Type SnapshotType = Resolver.GetNestedType("SourceInputSnapshot", Members)!;
    private static readonly Type LocatorType = Resolver.GetNestedType("TargetLocator", Members)!;

    [TestMethod]
    public void Unchanged_amended_rows_match_full_merger_with_fewer_copies_and_allocations()
    {
        var catalog = Catalog(Enumerable.Range(1, 128).Select(Row).ToArray());
        using var inputs = new Inputs(catalog, ("amend_", Catalog(Amend(2, "cost", "42"))));
        // Warm reflection/JIT and private indexes outside either allocation sample.
        _ = Resolve(inputs, 1, true); _ = Resolve(inputs, 2, true);
        _ = Resolve(inputs, 1, false);
        long copies = Copies(inputs.Snapshot), bytes = GC.GetAllocatedBytesForCurrentThread();
        var baseline = Enumerable.Range(1, 128).Select(i => Resolve(inputs, i, false)).ToArray();
        long baselineBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        long baselineCopies = Copies(inputs.Snapshot) - copies;
        copies = Copies(inputs.Snapshot); bytes = GC.GetAllocatedBytesForCurrentThread();
        var candidate = Enumerable.Range(1, 128).Select(i => Resolve(inputs, i, true)).ToArray();
        long candidateBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        long candidateCopies = Copies(inputs.Snapshot) - copies;
        CollectionAssert.AreEqual(baseline, candidate);
        Assert.AreEqual(256L, baselineCopies);
        Assert.AreEqual(2L, candidateCopies);
        Assert.IsTrue(candidateBytes < baselineBytes / 2,
            $"Expected material allocation reduction: {baselineBytes} -> {candidateBytes}");
        Console.WriteLine($"GEAR_COPY_SAMPLE baselineCopies={baselineCopies} candidateCopies={candidateCopies} baselineBytes={baselineBytes} candidateBytes={candidateBytes}");
    }

    [TestMethod]
    public void Parent_and_sibling_XPath_sees_complete_tree_and_matching_rows_fall_back()
    {
        foreach (string selector in new[]
        {
            $"following-sibling::gear[id='{Id(2)}']",
            $"../gear[id='{Id(2)}']",
            "not(following-sibling::gear)",
            "ancestor::chummer/gears/gear[name='Gear 2']"
        })
        {
            var amend = new XElement("gear", new XAttribute("xpathfilter", selector), new XElement("cost", "99"));
            using var inputs = new Inputs(Catalog(Row(1), Row(2)), ("amend_", Catalog(amend)));
            Assert.AreEqual(Resolve(inputs, 1, false), Resolve(inputs, 1, true), selector);
            Assert.AreEqual(selector == "not(following-sibling::gear)", Probe(inputs, 1, out _, out _), selector);
        }
        var nested = Amend(1, "cost", "77");
        nested.Element("cost")!.SetAttributeValue("xpathfilter", "preceding-sibling::name");
        using var nestedInputs = new Inputs(Catalog(Row(1)), ("amend_", Catalog(nested)));
        Assert.IsFalse(Probe(nestedInputs, 1, out _, out _));
        Assert.AreEqual(Resolve(nestedInputs, 1, false), Resolve(nestedInputs, 1, true));
    }

    [TestMethod]
    public void Ordered_override_remove_custom_add_and_replace_keep_original_merger()
    {
        var remove = new XElement("gear", new XAttribute("amendoperation", "remove"), new XElement("id", Id(1)));
        var replace = new XElement(Row(1)); replace.SetAttributeValue("amendoperation", "replace");
        replace.SetAttributeValue("addifnotfound", "true"); replace.Element("cost")!.Value = "88";
        foreach (var files in new[]
        {
            new[] { ("override_", Catalog(Amend(1, "cost", "22"))), ("amend_", Catalog(Amend(1, "cost", "33"))) },
            new[] { ("amend_", Catalog(remove)), ("custom_", Catalog(Row(1))), ("amend_", Catalog(replace)) },
            new[] { ("amend_", Catalog(remove)) },
            new[] { ("amend_", Catalog(new XElement("gear", new XAttribute("amendoperation", "addnode"), new XElement("id", Id(1))))) }
        })
        {
            using var inputs = new Inputs(Catalog(Row(1)), files);
            Assert.IsFalse(Probe(inputs, 1, out _, out _));
            Assert.AreEqual(Resolve(inputs, 1, false), Resolve(inputs, 1, true));
        }
        using var missing = new Inputs(Catalog(Row(2)), ("custom_", Catalog(Row(1))));
        Assert.IsFalse(Probe(missing, 1, out _, out _));
        Assert.AreEqual(Resolve(missing, 1, false), Resolve(missing, 1, true));
    }

    [TestMethod]
    public void Duplicates_name_aliases_and_detached_results_keep_snapshot_isolation()
    {
        var second = Row(2); second.Element("name")!.Value = "Gear 1";
        var catalog = Catalog(Row(1), Row(1), second);
        catalog.Root!.Add(new XElement("gears", Row(1)));
        using var inputs = new Inputs(catalog, ("custom_", Catalog(Row(1), Row(1))));
        Assert.IsTrue(Probe(inputs, 1, out var selected, out bool ambiguous));
        Assert.IsTrue(ambiguous);
        Assert.AreEqual(Resolve(inputs, 1, false), selected!.ToString(SaveOptions.DisableFormatting));
        selected.Element("name")!.Value = "Caller mutation";
        Assert.IsTrue(Probe(inputs, 1, out var reread, out _));
        Assert.AreEqual("Gear 1", reread!.Element("name")!.Value);
        Assert.IsTrue(Probe(inputs, 0, out var named, out ambiguous, "Gear 1"));
        Assert.IsTrue(ambiguous); Assert.AreEqual(Id(1), named!.Element("id")!.Value);
        using var customDuplicates = new Inputs(Catalog(Row(1)), ("custom_", Catalog(Row(1), Row(1))));
        Assert.IsTrue(Probe(customDuplicates, 1, out _, out ambiguous));
        Assert.IsTrue(ambiguous, "An ignored custom insertion must still contribute duplicate identity checks.");
        using var nameDuplicates = new Inputs(Catalog(Row(1), second), ("amend_", Catalog(Amend(3, "cost", "55"))));
        Assert.IsTrue(Probe(nameDuplicates, 0, out _, out ambiguous, "Gear 1"));
        Assert.IsTrue(ambiguous, "Different GUIDs with the same name must remain ambiguous for name lookup.");
        using var different = new Inputs(Catalog(Row(1)), ("amend_", Catalog(Amend(1, "cost", "55"))));
        Assert.IsFalse(Probe(different, 1, out _, out _));
        Assert.AreNotEqual(Resolve(inputs, 1, true), Resolve(different, 1, true));
    }

    [TestMethod]
    public void Changed_amend_bytes_invalidate_live_snapshot_and_new_snapshot_reads_change()
    {
        using var inputs = new Inputs(Catalog(Row(1)), ("amend_", Catalog(Amend(2, "cost", "42"))));
        Assert.IsTrue(Probe(inputs, 1, out _, out _));
        File.WriteAllText(inputs.Files[0].Path, Catalog(Amend(1, "cost", "changed length")).ToString());
        SnapshotType.GetMethod("ValidateKnownInputs", Members)!.Invoke(inputs.Snapshot, null);
        Assert.IsTrue((bool)SnapshotType.GetProperty("HasSourceDrift", Members)!.GetValue(inputs.Snapshot)!);
        using var fresh = new Inputs(Catalog(Row(1)), ("amend_", Catalog(Amend(1, "cost", "changed length"))));
        Assert.IsFalse(Probe(fresh, 1, out _, out _));
        StringAssert.Contains(Resolve(fresh, 1, true), "changed length");
    }

    [TestMethod]
    public void Malformed_selectors_and_documents_do_not_turn_into_unchanged_success()
    {
        using var badSelector = new Inputs(Catalog(Row(1)), ("amend_", Catalog(new XElement("gear",
            new XAttribute("xpathfilter", "["), new XElement("cost", "99")))));
        Assert.IsFalse(Probe(badSelector, 1, out _, out _));
        Assert.AreEqual("REFUSED", Resolve(badSelector, 1, true));
        using var badDocument = new Inputs(Catalog(Row(1)), ("amend_", Catalog(Row(2))));
        File.WriteAllText(badDocument.Files[0].Path, "<chummer>");
        Assert.IsFalse(Probe(badDocument, 1, out _, out _));
        Assert.AreEqual("REFUSED", Resolve(badDocument, 1, true));
    }

    private static bool Probe(Inputs inputs, int id, out XElement? target, out bool ambiguous, string name = "")
    {
        object?[] args = ["catalog", new[] { "gears" }, "gear", Locator(id, name), inputs.Files, true, true, null, false];
        bool result = (bool)SnapshotType.GetMethod("TryGetUnchangedGearTarget", Members)!.Invoke(inputs.Snapshot, args)!;
        target = (XElement?)args[7]; ambiguous = (bool)args[8]!; return result;
    }

    private static string Resolve(Inputs inputs, int id, bool optimized)
    {
        if (optimized && Probe(inputs, id, out var selected, out _))
            return selected!.ToString(SaveOptions.DisableFormatting);
        object?[] load = ["catalog", null];
        Assert.IsTrue((bool)SnapshotType.GetMethod("TryGetEffectiveDocument", Members)!.Invoke(inputs.Snapshot, load)!);
        var root = ((XDocument)load[1]!).Root!;
        var locator = Locator(id, "");
        XElement? target = (XElement?)Resolver.GetMethod("FindTarget", Members)!.Invoke(null, [root, new[] { "gears" }, "gear", locator]);
        foreach (var file in inputs.Files)
        {
            object?[] custom = [file.Path, null];
            if (!(bool)SnapshotType.GetMethod("TryLoadXml", Members)!.Invoke(inputs.Snapshot, custom)!) return "REFUSED";
            object?[] apply = [((XDocument)custom[1]!).Root, file.Prefix, new[] { "gears" }, "gear", locator,
                target, null, null, null, null, true];
            if (!(bool)Resolver.GetMethod("TryApplyCustomFile", Members)!.Invoke(null, apply)!) return "REFUSED";
            target = (XElement?)apply[5];
        }
        return target?.ToString(SaveOptions.DisableFormatting) ?? "MISSING";
    }

    private sealed class Inputs : IDisposable
    {
        private readonly string directory = Path.Combine(Path.GetTempPath(), "chummer-unchanged-gear-" + Guid.NewGuid().ToString("N"));
        public object Snapshot { get; }
        public (string Path, string Prefix)[] Files { get; }
        public Inputs(XDocument catalog, params (string Prefix, XDocument Document)[] files)
        {
            Directory.CreateDirectory(directory);
            Snapshot = Activator.CreateInstance(SnapshotType, Members, null, [null, true, false, null, null], null)!;
            SnapshotType.GetMethod("SetEffectiveDocument", Members)!.Invoke(Snapshot, ["catalog", catalog]);
            Files = files.Select((file, i) =>
            {
                string path = Path.Combine(directory, file.Prefix + i + "_gear.xml");
                file.Document.Save(path); return (path, file.Prefix);
            }).ToArray();
        }
        public void Dispose() => Directory.Delete(directory, recursive: true);
    }
    private static long Copies(object snapshot) => (int)SnapshotType.GetField("_returnedFullDocumentCopyCount", Members)!.GetValue(snapshot)!;
    private static object Locator(int id, string name) => LocatorType.GetMethod("Create", Members)!.Invoke(null, [id == 0 ? "" : Id(id), name])!;
    private static string Id(int id) => $"10000000-0000-0000-0000-{id:D12}";
    private static XElement Row(int id) => new("gear", new XElement("id", Id(id)), new XElement("name", "Gear " + id),
        new XElement("cost", "10"), new XElement("source", "SR5"));
    private static XElement Amend(int id, string field, string value) => new("gear", new XElement("id", Id(id)), new XElement(field, value));
    private static XDocument Catalog(params XElement[] rows) => new(new XElement("chummer", new XElement("gears", rows)));
}
