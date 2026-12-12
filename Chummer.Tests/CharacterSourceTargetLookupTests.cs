using System.Reflection;
using System.Xml.Linq;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterSourceTargetLookupTests
{
    private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly Type Resolver = typeof(FileSystemCharacterSourceDataResolver);
    private static readonly Type SnapshotType = Resolver.GetNestedType("SourceInputSnapshot", Members)!;
    private static readonly Type LocatorType = Resolver.GetNestedType("TargetLocator", Members)!;

    [TestMethod]
    public void Ordinary_catalog_walk_builds_one_index_and_shares_it_with_identity_reads()
    {
        var document = new XDocument(new XElement("chummer", new XElement("skills",
            Enumerable.Range(1, 128).Select(index => Row(index, "Skill " + index)))));
        var snapshot = Snapshot(document);
        foreach (var row in document.Descendants("skill"))
        {
            var locator = Locator(row.Element("id")!.Value, "");
            // Admission resolves the row and then its specialization source.
            for (int read = 0; read < 2; read++)
                Assert.IsTrue(XNode.DeepEquals(row, Read(snapshot, ["skills"], locator)));
            Assert.AreEqual(1, Field<int>(snapshot, "_targetLookupBuildCount"),
                "Ordinary reads must build the index before any strict identity query does.");
            object?[] identityArgs = ["catalog", new[] { "skills" }, "skill", locator, null, false];
            Assert.IsTrue((bool)SnapshotType.GetMethod("TryGetEffectiveIdentityTarget", Members)!.Invoke(snapshot, identityArgs)!);
            Assert.IsFalse((bool)identityArgs[5]!);
        }
        Assert.AreEqual(1, Field<int>(snapshot, "_targetLookupBuildCount"));
        Assert.AreEqual(128L, Field<long>(snapshot, "_targetLookupRowVisitCount"));
    }

    [TestMethod]
    public void Indexed_ordinary_lookup_matches_scan_for_aliases_duplicate_containers_and_shape_order()
    {
        var document = new XDocument(new XElement("chummer",
            new XElement("skills", Row(1, "Same"), Row(1, "Duplicate"), Row(2, "Case"),
                Row(0, "Zero"), new XElement("skill", new XElement("id", "invalid"), new XElement("name", "Name only"))),
            new XElement("skills", Row(3, "Second container only")),
            new XElement("other", Row(1, "Other first"), Row(3, "Other third")),
            new XElement("ignored", new XElement(XName.Get("skill", "urn:foreign"), new XElement("name", "Same")))));
        var snapshot = Snapshot(document);
        string[][] shapes = [["skills"], ["other", "skills"], ["skills", "other"], ["skills", "skills"], ["missing"], ["ignored"]];
        foreach (var shape in shapes)
        foreach (var locator in new[] { Locator(Id(1), "Wrong name"), Locator(Id(3), "Same"), Locator(Id(99), "Same"),
                     Locator("", " Same "), Locator("invalid", "Name only"), Locator("", "case"), Locator(Id(0), "Zero"), Locator("", "") })
        {
            var expected = (XElement?)Resolver.GetMethod("FindTarget", Members)!.Invoke(null,
                [document.Root, shape, "skill", locator]);
            var actual = Read(snapshot, shape, locator);
            Assert.IsTrue(XNode.DeepEquals(expected, actual), "Indexed selection must preserve the existing scan semantics.");
            Assert.AreNotSame(expected ?? document.Root, actual);
        }
        Assert.AreEqual(shapes.Length, Field<int>(snapshot, "_targetLookupBuildCount"));
        object?[] duplicateArgs = ["catalog", new[] { "skills" }, "skill", Locator(Id(1), ""), null, false];
        Assert.IsTrue((bool)SnapshotType.GetMethod("TryGetEffectiveIdentityTarget", Members)!.Invoke(snapshot, duplicateArgs)!);
        Assert.IsTrue((bool)duplicateArgs[5]!, "Ordinary reuse must not hide duplicate identity from strict readers.");
    }

    [TestMethod]
    public void Rows_are_detached_and_same_key_in_another_snapshot_cannot_reuse_old_source()
    {
        var original = Snapshot(new XDocument(new XElement("chummer", new XElement("skills", Row(1, "Original")))));
        var amended = Snapshot(new XDocument(new XElement("chummer", new XElement("skills", Row(1, "Amended")))));
        var locator = Locator(Id(1), "");
        var returned = Read(original, ["skills"], locator)!;
        returned.Element("name")!.Value = "Caller mutation";
        Assert.AreEqual("Original", Read(original, ["skills"], locator)!.Element("name")!.Value);
        Assert.AreEqual("Amended", Read(amended, ["skills"], locator)!.Element("name")!.Value);
        Assert.AreNotSame(Field<object>(original, "_targetLookups"), Field<object>(amended, "_targetLookups"));
        Assert.AreEqual(1, Field<int>(original, "_targetLookupBuildCount"));
        Assert.AreEqual(1, Field<int>(amended, "_targetLookupBuildCount"));
    }

    [TestMethod]
    public void Replacing_effective_document_retires_its_old_index_and_copies_caller_input()
    {
        var snapshot = Snapshot(new XDocument(new XElement("chummer", new XElement("skills", Row(1, "Original")))));
        var locator = Locator(Id(1), "");
        Assert.AreEqual("Original", Read(snapshot, ["skills"], locator)!.Element("name")!.Value);
        var replacement = new XDocument(new XElement("chummer", new XElement("skills", Row(1, "Replacement"))));
        SnapshotType.GetMethod("SetEffectiveDocument", Members)!.Invoke(snapshot, ["catalog", replacement]);
        Assert.AreEqual(0, Field<System.Collections.IDictionary>(snapshot, "_targetLookups").Count);
        replacement.Descendants("name").Single().Value = "Caller mutation";
        Assert.AreEqual("Replacement", Read(snapshot, ["skills"], locator)!.Element("name")!.Value);
        Assert.AreEqual(2, Field<int>(snapshot, "_targetLookupBuildCount"));
        Assert.AreEqual(1, Field<System.Collections.IDictionary>(snapshot, "_targetLookups").Count);
    }

    [TestMethod]
    public void Missing_document_and_missing_target_keep_distinct_results()
    {
        var snapshot = Snapshot(new XDocument(new XElement("chummer")));
        object?[] args = ["missing", new[] { "skills" }, "skill", Locator(Id(1), ""), null];
        Assert.IsFalse((bool)SnapshotType.GetMethod("TryGetEffectiveTarget", Members)!.Invoke(snapshot, args)!);
        Assert.IsNull(args[4]);
        Assert.AreEqual(0, Field<int>(snapshot, "_targetLookupBuildCount"));
        Assert.IsNull(Read(snapshot, ["skills"], Locator(Id(1), "")));
        Assert.AreEqual(1, Field<int>(snapshot, "_targetLookupBuildCount"));
        Assert.AreEqual(0L, Field<long>(snapshot, "_targetLookupRowVisitCount"));
    }

    private static object Snapshot(XDocument document)
    {
        // Unit-test the private immutable-tree lookup only; this does not issue
        // a capture/admission or bypass the integration path's byte fences.
        var snapshot = Activator.CreateInstance(SnapshotType, Members, null, [null, false, false, null, null], null)!;
        SnapshotType.GetMethod("SetEffectiveDocument", Members)!.Invoke(snapshot, ["catalog", document]);
        return snapshot;
    }

    private static object Locator(string id, string name) => LocatorType.GetMethod("Create", Members)!.Invoke(null, [id, name])!;
    private static XElement? Read(object snapshot, string[] containers, object locator)
    {
        object?[] args = ["catalog", containers, "skill", locator, null];
        Assert.IsTrue((bool)SnapshotType.GetMethod("TryGetEffectiveTarget", Members)!.Invoke(snapshot, args)!);
        return (XElement?)args[4];
    }

    private static T Field<T>(object owner, string name) => (T)SnapshotType.GetField(name, Members)!.GetValue(owner)!;
    private static string Id(int index) => index == 0 ? Guid.Empty.ToString("D") : $"10000000-0000-0000-0000-{index:D12}";
    private static XElement Row(int index, string name) => new("skill", new XElement("id", Id(index)), new XElement("name", name));
}
