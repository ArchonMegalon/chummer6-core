using System.Reflection;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow("gears", "gear")]
    [DataRow("armors", "armor")]
    [DataRow("weapons", "weapon")]
    [DataRow("vehicles", "vehicle")]
    public void InventoryRead3475_detached_reordered_rows_preserve_equivalence_and_bytes(string container, string kind)
    {
        var original = InventoryRows3475(container, kind);
        var compiled = XElement.Parse(original.ToString(), LoadOptions.PreserveWhitespace);
        compiled.Element(container)!.ReplaceNodes(compiled.Element(container)!.Elements().Reverse().ToArray());
        compiled.Element(container)!.Add(new XElement(kind,
            new XElement("guid", "ce3878ab-cd4c-4255-b505-39f27f2d1281"), new XElement("name", "New purchase")));
        string originalBytes = original.ToString(SaveOptions.DisableFormatting);
        string compiledBytes = compiled.ToString(SaveOptions.DisableFormatting);

        Assert.IsTrue(InventoryRowsMatch3475(original, compiled));
        Assert.IsTrue(InventoryRowsMatch3475(new XElement(original), new XElement(compiled)));
        Assert.AreEqual(originalBytes, original.ToString(SaveOptions.DisableFormatting));
        Assert.AreEqual(compiledBytes, compiled.ToString(SaveOptions.DisableFormatting));
    }

    [TestMethod]
    [DataRow("nested-owner")]
    [DataRow("nested-value")]
    [DataRow("attribute")]
    [DataRow("player-text")]
    [DataRow("cdata")]
    [DataRow("xml-space")]
    [DataRow("mixed-content")]
    public void InventoryRead3475_same_mutable_graph_refuses_nested_and_text_drift(string drift)
    {
        var original = InventoryRows3475("weapons", "weapon");
        var compiled = new XElement(original);
        Assert.IsTrue(InventoryRowsMatch3475(original, compiled));
        var row = compiled.Element("weapons")!.Elements().First();
        var child = row.Element("children")!.Element("gear")!;
        switch (drift)
        {
            case "nested-owner": child.SetElementValue("guid", "ce3878ab-cd4c-4255-b505-39f27f2d1281"); break;
            case "nested-value": child.SetElementValue("rating", 2); break;
            case "attribute": child.SetAttributeValue("extra", "changed"); break;
            case "player-text": row.SetElementValue("notes", " player note "); break;
            case "cdata": row.Element("notes")!.ReplaceNodes(new XCData("player note")); break;
            case "xml-space": child.SetAttributeValue(XNamespace.Xml + "space", "preserve"); break;
            case "mixed-content": child.Add(new XText("changed")); break;
            default: Assert.Fail("Unknown drift case."); break;
        }
        string changed = compiled.ToString(SaveOptions.DisableFormatting);
        Assert.IsFalse(InventoryRowsMatch3475(original, compiled));
        Assert.AreEqual(changed, compiled.ToString(SaveOptions.DisableFormatting));
        // The comparison has no identity cache, including after a refusal.
        compiled.ReplaceNodes(original.Elements().Select(element => new XElement(element)));
        Assert.IsTrue(InventoryRowsMatch3475(original, compiled));
    }

    [TestMethod]
    [DataRow("duplicate")]
    [DataRow("empty")]
    [DataRow("malformed")]
    public void InventoryRead3475_new_owners_cannot_hide_invalid_nested_identities(string drift)
    {
        var original = InventoryRows3475("gears", "gear");
        var compiled = new XElement(original);
        string id = drift switch
        {
            "duplicate" => original.Descendants("guid").Last().Value,
            "empty" => Guid.Empty.ToString("D"),
            _ => "not-a-guid"
        };
        compiled.Element("gears")!.Add(new XElement("gear",
            new XElement("children", new XElement("gear", new XElement("guid", id)))));
        Assert.IsFalse(InventoryRowsMatch3475(original, compiled));
    }

    [TestMethod]
    public void InventoryRead3475_counts_exact_owner_rows_and_repeated_effects()
    {
        // Isolate row multiplicity from the independent GUID and sheet checks.
        var original = XElement.Parse("<character><gears><gear><name>Retained</name></gear></gears>"
            + "<improvements><effect><value>1</value></effect><effect><value>1</value></effect>"
            + "<effect><value>2</value></effect></improvements></character>");
        var compiled = new XElement(original);
        Assert.IsTrue(InventoryRowsMatch3475(original, compiled));
        compiled.Element("gears")!.Add(new XElement(compiled.Element("gears")!.Elements().Single()));
        Assert.IsFalse(InventoryRowsMatch3475(original, compiled));
        compiled = new XElement(original);
        compiled.Element("improvements")!.Elements().First().Remove();
        Assert.IsFalse(InventoryRowsMatch3475(original, compiled));
        compiled.Element("improvements")!.Add(new XElement("effect", new XElement("value", 2)));
        Assert.IsFalse(InventoryRowsMatch3475(original, compiled), "A different effect cannot replace a repeated effect.");
        compiled.Element("improvements")!.Add(new XElement("effect", new XElement("value", 1)));
        Assert.IsTrue(InventoryRowsMatch3475(original, compiled), "Additional effects are allowed; all originals remain required.");
        compiled.Element("gears")!.Elements().Single().Remove();
        Assert.IsFalse(InventoryRowsMatch3475(original, compiled));
    }

    [TestMethod]
    public void InventoryRead3475_many_new_effects_do_not_hide_missing_original_or_duplicate_gear()
    {
        var original = XElement.Parse("<character><gears><gear>Original</gear></gears>"
            + "<improvements><effect>0</effect></improvements></character>");
        var candidate = new XElement(original);
        var effects = candidate.Element("improvements")!;
        effects.ReplaceNodes(Enumerable.Range(1, 1000).Select(value => new XElement("effect", value)));
        Assert.IsFalse(InventoryRowsMatch3475(original, candidate));
        effects.Add(new XElement("effect", 0), new XElement("effect", 0));
        Assert.IsTrue(InventoryRowsMatch3475(original, candidate));
        candidate.Element("gears")!.Add(new XElement("gear", "Original"));
        Assert.IsFalse(InventoryRowsMatch3475(original, candidate));
    }

    [TestMethod]
    [DataRow("gears")]
    [DataRow("armors")]
    [DataRow("weapons")]
    [DataRow("vehicles")]
    public void InventoryRead3475_duplicate_containers_refuse_even_without_retained_rows(string container)
    {
        var original = new XElement("character");
        var compiled = new XElement("character", new XElement(container));
        Assert.IsTrue(InventoryRowsMatch3475(original, compiled));
        compiled.Add(new XElement(container));
        Assert.IsFalse(InventoryRowsMatch3475(original, compiled));
    }

    private static XElement InventoryRows3475(string container, string kind)
        => new("character", new XElement(container,
            new XElement(kind,
                new XElement("guid", "f8d891c8-1ad9-4bf3-bdc6-7c12fca04244"),
                new XElement("notes", "player note"),
                new XElement("children", new XElement("gear",
                    new XElement("guid", "081dc60a-45e8-4879-abd3-d0cc1c6e2cb1"), new XElement("rating", 1)))),
            new XElement(kind, new XElement("guid", "ffca653a-20a0-4b74-900e-8ee8da9fc46e"),
                new XElement("notes", "other row"))));

    private static bool InventoryRowsMatch3475(XElement original, XElement compiled)
    {
        // Exercise only the structural gate changed here. A true result still
        // needs both current-source fences and the independent sheet compiler.
        var type = typeof(CharacterCreationCompletionReviewService).Assembly
            .GetType("Chummer.Application.Characters.CharacterCreationOriginalInventory3475", throwOnError: true)!;
        var method = type.GetMethod("MatchesRetainedRows3475", BindingFlags.Static | BindingFlags.NonPublic)!;
        return (bool)method.Invoke(null, new object[] { original, compiled })!;
    }
}
