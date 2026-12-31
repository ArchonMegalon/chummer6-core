using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationLoadoutSourceProjectorTests
{
    [TestMethod]
    [DataRow(CharacterCreationLoadoutKinds.Weapon)]
    [DataRow(CharacterCreationLoadoutKinds.Armor)]
    public void Scalar_projection_preserves_text_and_canonical_replay_after_live_source_edits(string kind)
    {
        XElement source = Source(kind, out XElement category);
        XElement name = source.Element("name")!;
        string originalName = name.Value;
        name.ReplaceNodes(new XText(originalName[..3]), new XComment("scalar comment"),
            new XProcessingInstruction("scalar", "test"), new XCData(originalName[3..]));
        source.AddFirst(new XComment("before fields"), new XProcessingInstruction("scalar", "test"));
        source.Add(new XComment("after fields"));
        string originalXml = source.ToString(SaveOptions.DisableFormatting);
        var first = Project(source, category);
        Assert.IsTrue(first.IsSelectable);
        Assert.AreEqual(originalName, first.Name);
        Assert.AreEqual("SR5", first.SourceBook);
        Assert.AreEqual(kind == CharacterCreationLoadoutKinds.Weapon ? "425" : "437", first.Page);
        Assert.AreEqual(kind == CharacterCreationLoadoutKinds.Weapon ? 320m : 1000m, first.UnitCost);
        Assert.AreEqual(originalXml, first.SourceNodeXml);
        byte[] originalRow = JsonSerializer.SerializeToUtf8Bytes(first);

        name.Value = "Changed name";
        source.SetElementValue("source", "Changed book");
        source.SetElementValue("page", "900");
        source.SetElementValue("cost", "640");
        var changed = Project(source, category);
        Assert.IsTrue(changed.IsSelectable);
        Assert.AreEqual("Changed name", changed.Name);
        Assert.AreEqual("Changed book", changed.SourceBook);
        Assert.AreEqual("900", changed.Page);
        Assert.AreEqual(640m, changed.UnitCost);
        Assert.AreNotEqual(first.SourceNodeDigest, changed.SourceNodeDigest);
        Assert.AreNotEqual(first.OptionDigest, changed.OptionDigest);
        CollectionAssert.AreEqual(originalRow, JsonSerializer.SerializeToUtf8Bytes(first));

        source.ReplaceNodes(XElement.Parse(originalXml).Nodes());
        CollectionAssert.AreEqual(originalRow, JsonSerializer.SerializeToUtf8Bytes(Project(source, category)));
    }

    [TestMethod]
    [DataRow("id")]
    [DataRow("name")]
    [DataRow("category")]
    [DataRow("cost")]
    [DataRow("avail")]
    [DataRow("source")]
    [DataRow("page")]
    public void Missing_nested_and_nonadjacent_duplicate_scalars_preserve_row_failure_semantics(string field)
    {
        foreach (string kind in new[] { CharacterCreationLoadoutKinds.Weapon, CharacterCreationLoadoutKinds.Armor })
        foreach (string shape in new[] { "missing", "nested", "duplicate" })
        {
            XElement source = Source(kind, out XElement category);
            XElement scalar = source.Element(field)!;
            if (shape == "missing") scalar.Remove();
            else if (shape == "nested") scalar.ReplaceNodes(new XElement("value", scalar.Value));
            else source.Add(new XComment("between matching fields"), new XProcessingInstruction("scalar", "test"),
                new XElement(field, scalar.Value));

            bool projected = CharacterCreationLoadoutSourceProjector.TryCreateOption(kind, source, category,
                true, 12, out var option);
            string context = $"{kind}/{field}/{shape}";
            if (field is "id" or "name" or "category")
            {
                Assert.IsFalse(projected, context);
                Assert.IsNull(option, context);
                continue;
            }
            Assert.IsTrue(projected, context);
            Assert.IsNotNull(option, context);
            Assert.IsFalse(option.IsSelectable, context);
            CollectionAssert.Contains(option.Blockers.ToArray(), CharacterCreationLoadoutBlockers.UnsupportedSemantics, context);
            if (field == "source") Assert.AreEqual(string.Empty, option.SourceBook, context);
            if (field == "page") Assert.AreEqual(string.Empty, option.Page, context);
            if (field == "cost")
            {
                Assert.IsFalse(option.PricingIsExact, context);
                Assert.AreEqual(0m, option.UnitCost, context);
            }
            if (field == "avail")
            {
                Assert.IsFalse(option.AvailabilityIsExact, context);
                Assert.AreEqual(0, option.Availability, context);
            }
        }
    }

    [TestMethod]
    [DataRow(CharacterCreationLoadoutKinds.Weapon)]
    [DataRow(CharacterCreationLoadoutKinds.Armor)]
    public void Scalar_projection_rejects_namespaced_source_nodes(string kind)
    {
        XElement source = Source(kind, out XElement category);
        source.Add(new XElement(XName.Get("name", "urn:projector-test"), "Namespaced name"));
        // The serialized source must also pass the catalog's namespace-free XML validation.
        Assert.IsFalse(CharacterCreationLoadoutSourceProjector.TryCreateOption(kind, source, category,
            true, 12, out var option));
        Assert.IsNull(option);
    }

    [TestMethod]
    [DataRow(CharacterCreationLoadoutKinds.Weapon)]
    [DataRow(CharacterCreationLoadoutKinds.Armor)]
    public void Scalar_projection_keeps_direct_name_but_blocks_nested_lookalike(string kind)
    {
        XElement source = Source(kind, out XElement category);
        string name = source.Element("name")!.Value;
        source.Add(new XElement("notes", new XElement("name", "Nested name")));
        var option = Project(source, category);
        Assert.AreEqual(name, option.Name);
        Assert.IsFalse(option.IsSelectable);
        CollectionAssert.Contains(option.Blockers.ToArray(), CharacterCreationLoadoutBlockers.UnsupportedSemantics);
    }

    private static CharacterCreationLoadoutCatalogOption Project(XElement source, XElement category)
    {
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryCreateOption(source.Name.LocalName, source,
            category, true, 12, out var option));
        Assert.IsNotNull(option);
        return option;
    }

    private static XElement Source(string kind, out XElement category)
    {
        if (kind == CharacterCreationLoadoutKinds.Weapon)
        {
            category = new XElement("category", new XAttribute("type", "gun"), "Light Pistols");
            return XElement.Parse("""
                <weapon><id>676660a2-3320-4b4a-acaf-f645f2ba6cd7</id><name>Colt America L36</name>
                <category>Light Pistols</category><type>Ranged</type><conceal>-2</conceal><accuracy>7</accuracy>
                <reach>0</reach><damage>7P</damage><ap>-</ap><mode>SA</mode><rc>0</rc><ammo>11(c)</ammo>
                <avail>4R</avail><cost>320</cost><source>SR5</source><page>425</page></weapon>
                """);
        }
        category = new XElement("category", "Armor");
        return XElement.Parse("""
            <armor><id>36a4cd30-c32c-44d0-847a-0c15fb51072a</id><name>Armor Jacket</name><category>Armor</category>
            <armor>12</armor><armorcapacity>12</armorcapacity><avail>2</avail><cost>1000</cost><source>SR5</source><page>437</page></armor>
            """);
    }
}
