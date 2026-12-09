using System.Reflection;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterRetainedDeviceAutosoftTests
{
    // Modeled native shapes exercise the retained-price adapter. They are NOT Windows
    // purchase receipts or evidence of an end-to-end portable-runner journey.
    private const BindingFlags Hidden = BindingFlags.Static | BindingFlags.NonPublic;
    private const string Settings = "<settings><multiplyrestrictedcost>False</multiplyrestrictedcost><multiplyforbiddencost>False</multiplyforbiddencost></settings>";
    private static readonly Guid Rcc = Guid.Parse("75500000-0000-4000-8000-000000000003");
    private static readonly Guid Targeting = CharacterDroneAutosoftTransaction.TargetingSourceId;
    private static readonly Guid Maneuvering = Guid.Parse("9d81218f-ee70-4304-9a09-ac865d84b8e0");

    [TestMethod]
    public void Typed_copy_uses_current_source_price_and_preserves_every_saved_byte()
    {
        foreach (bool weapon in new[] { true, false })
        {
            var f = Fixture(weapon, "Rating * 750");
            string original = f.Saved.ToString(SaveOptions.DisableFormatting);
            var result = Project(f.Context, f.Saved);
            Assert.IsNotNull(result);
            Assert.AreEqual(2250m, Property<decimal>(result, "UnitCost"));
            Assert.AreEqual(2250m, Property<decimal>(result, "TotalCost"));
            Assert.AreEqual(original, Property<string>(result, "Payload"));
            Assert.AreEqual(original, f.Saved.ToString(SaveOptions.DisableFormatting));
            f.Saved.Element("bonus")!.RemoveNodes(); // Gear.Save drops an empty-InnerText selector.
            f.Saved.Element("qty")!.Value = "1.0";
            Assert.IsNotNull(Project(f.Context, f.Saved));
        }
    }

    [TestMethod]
    public void Zero_cost_clones_unknown_choices_wrong_types_and_stale_sources_are_refused()
    {
        foreach (var change in new Action<XElement>[]
        {
            x => x.SetElementValue("cost", "0"),
            x => x.SetElementValue("cost", "Rating * 400"),
            x => x.SetElementValue("extra", "Unresolved same-label weapon"),
            x => x.SetElementValue("forcedvalue", "Other weapon"),
            x => x.SetElementValue("parentid", Guid.NewGuid().ToString("D")),
            x => x.SetElementValue("qty", "2"),
            x => x.SetElementValue("rating", "7"),
            x => x.Element("bonus")!.Add(new XElement("armor", "10")),
            x => x.Element("children")!.Add(new XElement("gear")),
            x => x.Add(new XElement("unconsumed", "True"))
        })
        {
            var f = Fixture(true); change(f.Saved);
            string original = f.Saved.ToString(SaveOptions.DisableFormatting);
            Assert.IsNull(Project(f.Context, f.Saved));
            Assert.AreEqual(original, f.Saved.ToString(SaveOptions.DisableFormatting));
        }
        var melee = Fixture(true);
        melee.Context.ReplaceSelection("type", "Melee");
        Assert.IsNull(Project(melee.Context, melee.Saved));
        var ambiguous = Fixture(true); ambiguous.Context.Ambiguous = true;
        Assert.IsNull(Project(ambiguous.Context, ambiguous.Saved));
        var drift = Fixture(true); drift.Context.DriftAfterRead = true;
        Assert.IsNull(Project(drift.Context, drift.Saved));
    }

    [TestMethod]
    public void Selector_amendments_and_effects_are_not_interpreted_as_free_text()
    {
        foreach (string field in new[] { "xpath", "xml", "allowedit" })
        {
            var f = Fixture(true);
            var source = XElement.Parse(f.Context.Gear.SourceXml);
            source.Element("bonus")!.Element("selecttext")!.SetAttributeValue(field, "unsupported");
            f.Context.Gear = f.Context.Gear with { SourceXml = source.ToString(SaveOptions.DisableFormatting) };
            Assert.IsNull(Project(f.Context, f.Saved));
        }
    }

    [TestMethod]
    public void Same_label_paid_copies_keep_distinct_identity_and_stock_grants_stay_exact()
    {
        var f = Fixture(true);
        var package = Package(f.Saved, new XElement(f.Saved));
        package.Saved.Element("children")!.Elements("gear").Last().SetElementValue("guid", Guid.NewGuid().ToString("D"));
        string original = package.Saved.ToString(SaveOptions.DisableFormatting);
        var result = PackageProject(f.Context, package);
        Assert.IsTrue(result.Accepted);
        Assert.AreEqual(100m, result.Unit); // Root price never absorbs/loses independently owned copies.
        Assert.AreEqual(2, result.Copies.Length);
        Assert.AreEqual(2, result.Copies.Select(c => Property<Guid>(c, "InstanceId")).Distinct().Count());
        Assert.AreEqual(3000m, result.Copies.Sum(c => Property<decimal>(c, "TotalCost")));
        Assert.AreEqual(original, result.Payload);
        Assert.AreEqual(original, package.Saved.ToString(SaveOptions.DisableFormatting));
        var children = package.Saved.Element("children")!.Elements("gear").ToArray();
        children[2].SetElementValue("guid", children[1].Element("guid")!.Value);
        Assert.IsFalse(PackageProject(f.Context, package).Accepted);
    }

    [TestMethod]
    public void Typed_additions_cannot_relax_stock_package_identity_or_cost()
    {
        foreach (string field in new[] { "guid", "sourceid", "parentid", "cost" })
        {
            var f = Fixture(true); var package = Package(f.Saved);
            package.Saved.Element("children")!.Elements("gear").First().SetElementValue(field,
                field == "cost" ? "20" : Guid.NewGuid().ToString("D"));
            Assert.IsFalse(PackageProject(f.Context, package).Accepted, field);
        }
        var zero = Fixture(true); zero.Saved.SetElementValue("cost", "0");
        Assert.IsFalse(PackageProject(zero.Context, Package(zero.Saved)).Accepted);
    }

    [TestMethod]
    public void Native_rcc_text_selection_is_inert_and_cannot_hide_linked_modifiers()
    {
        var f = Fixture(true);
        Guid consoleSourceId = Guid.Parse("c8642e4c-6d1e-4338-8a7b-dd63c866a485");
        var consoleSource = XElement.Parse($"<gear><id>{consoleSourceId:D}</id><name>Vulcan Liegelord</name><category>Rigger Command Consoles</category><devicerating>5</devicerating><dataprocessing>5</dataprocessing><programs>5</programs></gear>");
        var root = XElement.Parse($"<character><created>True</created><gears><gear><sourceid>{consoleSourceId:D}</sourceid><guid>{Rcc:D}</guid><name>Vulcan Liegelord</name><category>Rigger Command Consoles</category><devicerating>5</devicerating><dataprocessing>5</dataprocessing><programlimit>5</programlimit><equipped>True</equipped><qty>1</qty><parentid/><children/></gear></gears><improvements/></character>");
        root.Element("gears")!.Element("gear")!.Element("children")!.Add(new XElement(f.Saved));
        var effect = XElement.Parse($"<improvement><target/><improvedname>Ares Alpha</improvedname><sourcename>{f.Saved.Element("guid")!.Value}</sourcename><min>0</min><max>0</max><aug>0</aug><augmax>0</augmax><val>0</val><rating>1</rating><exclude/><condition/><improvementttype>Text</improvementttype><improvementsource>Gear</improvementsource><custom>False</custom><customname/><customid/><customgroup/><addtorating>0</addtorating><enabled>1</enabled><order>0</order><unique/></improvement>");
        root.Element("improvements")!.Add(effect);
        string? Blocker(XElement character) => CharacterDroneAutosoftTransaction.Capture(character.ToString(),
            [consoleSource, XElement.Parse(f.Context.Gear.SourceXml)], []).Consoles!.Single().Copies.Single().Blocker;
        Assert.IsNull(Blocker(root));
        foreach (var change in new Action<XElement>[]
        {
            e => e.SetElementValue("val", "1"),
            e => e.SetElementValue("enabled", "0"),
            e => e.SetElementValue("improvedname", "Other weapon"),
            e => e.SetElementValue("improvementttype", "Armor"),
            e => e.SetElementValue("sourcename", e.Element("sourcename")!.Value + "Wireless"),
            e => e.Add(new XElement("val", "0")),
            e => e.Add(new XElement("hiddenbonus", "10"))
        })
        {
            var candidate = new XElement(root); change(candidate.Element("improvements")!.Element("improvement")!);
            Assert.IsNotNull(Blocker(candidate));
        }
        root.Element("improvements")!.Add(new XElement(effect));
        Assert.IsNotNull(Blocker(root));
    }

    private static object? Project(Context context, XElement saved)
    {
        object?[] args = [context, saved, Rcc, Settings, null];
        bool ok = (bool)typeof(CharacterCurrentRuleEnvironmentConsumers)
            .GetMethod("TryCurrentRetainedDeviceAutosoft", Hidden)!.Invoke(null, args)!;
        return ok ? args[4] : null;
    }

    [TestMethod]
    public void Rcc_capacity_requires_paid_copy_source_proof_and_unchanged_stock()
    {
        bool Capacity(Context context, PackageData package, IReadOnlySet<Guid> checkedSelections)
            => (bool)typeof(CharacterCreationLegacySourceProjector).Assembly
                .GetType("Chummer.Application.Characters.CharacterSheetOwnerGraph")!
                .GetMethod("IsZeroCapacityRccWithPaidAutosofts", Hidden)!.Invoke(null,
                    [context, XElement.Parse(package.Source.SourceXml),
                        package.Included.Select(row => XElement.Parse(row.SourceNodeXml)), package.Saved,
                        Settings, checkedSelections])!;
        foreach (bool weapon in new[] { true, false })
        {
            var f = Fixture(weapon); var package = Package(f.Saved);
            var ids = new HashSet<Guid> { Guid.Parse(f.Saved.Element("guid")!.Value) };
            string original = package.Saved.ToString(SaveOptions.DisableFormatting);
            Assert.IsTrue(Capacity(f.Context, package, ids));
            Assert.AreEqual(original, package.Saved.ToString(SaveOptions.DisableFormatting));
            Assert.IsFalse(Capacity(f.Context, package, new HashSet<Guid>()), "uncompiled selection");
            foreach (var change in new Action<XElement>[]
            {
                c => c.SetElementValue("cost", "0"),
                c => c.SetElementValue("capacity", "[1]"),
                c => c.SetElementValue("armorcapacity", "[1]"),
                c => c.SetElementValue("extra", "unresolved")
            })
            {
                var invalid = package with { Saved = new XElement(package.Saved) };
                change(invalid.Saved.Element("children")!.Elements("gear").Last());
                Assert.IsFalse(Capacity(f.Context, invalid, ids));
            }
            var changedStock = package with { Saved = new XElement(package.Saved) };
            changedStock.Saved.Element("children")!.Elements("gear").First().SetElementValue("cost", "20");
            Assert.IsFalse(Capacity(f.Context, changedStock, ids));
            // Even a matching amended source/saved declaration must consume zero.
            var amendedSource = XElement.Parse(f.Context.Gear.SourceXml);
            amendedSource.SetElementValue("capacity", "[1]");
            f.Context.Gear = f.Context.Gear with { SourceXml = amendedSource.ToString() };
            package.Saved.Element("children")!.Elements("gear").Last().SetElementValue("capacity", "[1]");
            Assert.IsFalse(Capacity(f.Context, package, ids));
        }
    }
    private static T Property<T>(object value, string name) => (T)value.GetType().GetProperty(name)!.GetValue(value)!;

    private sealed record PackageData(CharacterCareerGearPurchaseSource Source,
        IReadOnlyList<CharacterCreationGearIncludedSource> Included, XElement Saved);

    private static PackageData Package(params XElement[] copies)
    {
        Guid sourceId = Guid.Parse("75500000-0000-4000-8000-000000000001");
        var child = XElement.Parse("<gear><id>75500000-0000-4000-8000-000000000002</id><name>Test child</name><category>Electronics Accessories</category><rating>0</rating><avail>0</avail><cost>20</cost><source>SR5</source><page>1</page></gear>");
        var root = XElement.Parse($"<gear><id>{sourceId:D}</id><name>Test RCC</name><category>Rigger Command Consoles</category><rating>0</rating><avail>0</avail><cost>100</cost><source>SR5</source><page>1</page><gears><usegear><name>Test child</name><category>Electronics Accessories</category></usegear></gears></gear>");
        Assert.IsTrue(CharacterCreationLegacySourceProjector.TryResolveIncludedGearSources(root.ToString(), [child], out var included));
        object?[] args = [root, included, Rcc.ToString("D"), 1, null, null];
        Assert.IsTrue((bool)typeof(CharacterCreationLegacySourceProjector).GetMethod("TryBuildIncludedTree", Hidden)!.Invoke(null, args)!);
        var saved = (XElement)args[4]!;
        foreach (var copy in copies) saved.Element("children")!.Add(new XElement(copy));
        string digest = "sha256:" + new string('a', 64);
        return new(new(sourceId, "Test RCC", "SR5", root.ToString(), digest, digest, digest), included!, saved);
    }

    private static (bool Accepted, decimal Unit, object[] Copies, string Payload) PackageProject(Context context, PackageData f)
    {
        var request = new CharacterCareerGearPurchaseRequest(new("retained-tests"), Guid.Empty, f.Source.SourceId, 0, 1, DateTime.UnixEpoch);
        object?[] args = [context, f.Source, f.Included, f.Saved, request, Settings, Rcc, null, 0m, 0m, 0, "", null];
        bool accepted = (bool)typeof(CharacterCurrentRuleEnvironmentConsumers).GetMethod("TryProjectRetainedRccWithAutosofts", Hidden)!.Invoke(null, args)!;
        return (accepted, (decimal)args[8]!, accepted ? ((System.Collections.IEnumerable)args[12]!).Cast<object>().ToArray() : [], (string)args[7]!);
    }

    private static (Context Context, XElement Saved) Fixture(bool weapon, string cost = "Rating * 500")
    {
        Guid id = weapon ? Targeting : Maneuvering;
        string name = weapon ? "[Weapon] Targeting Autosoft" : "[Model] Maneuvering Autosoft";
        string kind = weapon ? "Weapon" : "Vehicle", choice = weapon ? "Ares Alpha" : "MCT Fly-Spy";
        string xml = weapon ? "weapons.xml" : "vehicles.xml";
        string xpath = weapon ? "/chummer/weapons/weapon[type = 'Ranged']" : "/chummer/vehicles/vehicle";
        var source = XElement.Parse($"<gear><id>{id:D}</id><name>{name}</name><category>Autosofts</category><rating>6</rating><source>SR5</source><page>270</page><avail>Rating * 2</avail><cost>{cost}</cost><bonus><selecttext xml=\"{xml}\" xpath=\"{xpath}\" allowedit=\"True\" /></bonus></gear>");
        string digest = "sha256:" + new string('a', 64);
        var gearReceipt = new CharacterSheetOwnerSource("Gear", id, name, "SR5", source.ToString(), digest, digest, digest, digest);
        Guid choiceId = Guid.Parse("75500000-0000-4000-8000-000000000009");
        string selectedXml = $"<{kind.ToLowerInvariant()}><id>{choiceId:D}</id><name>{choice}</name><source>SR5</source><type>Ranged</type></{kind.ToLowerInvariant()}>";
        var context = new Context(gearReceipt, new(kind, choiceId, choice, "SR5", selectedXml, digest, digest, digest, digest));
        var scalar = new XElement(source); scalar.Element("bonus")!.Remove();
        var item = new CharacterCareerGearPurchaseSource(id, name, "SR5", scalar.ToString(), digest, digest, digest);
        var request = new CharacterCareerGearPurchaseRequest(new("retained-tests"), Guid.NewGuid(), id, 3, 1, DateTime.UnixEpoch);
        object?[] args = [item, request, Settings, Guid.NewGuid(), null, 0m, 0m, 0, "", ""];
        Assert.IsTrue((bool)typeof(CharacterCreationLegacySourceProjector).GetMethod("TryBuildCareerPurchasedGear", Hidden)!.Invoke(null, args)!);
        var saved = XElement.Parse((string)args[4]!);
        saved.Element("bonus")!.ReplaceWith(new XElement(source.Element("bonus")!));
        saved.Element("extra")!.Value = choice;
        saved.Element("parentid")!.Value = Rcc.ToString("D");
        return (context, saved);
    }

    private sealed class Context(CharacterSheetOwnerSource gear, CharacterSheetOwnerSource selected) : ICharacterSheetOwnerSourceContext
    {
        public CharacterSheetOwnerSource Gear = gear;
        public bool Ambiguous, DriftAfterRead;
        private int gearReads;
        public bool TryResolveSheetOwnerSource(string kind, Guid id, out CharacterSheetOwnerSource? source)
        {
            source = kind == "Gear" && id == Gear.SourceId ? Gear : kind == selected.Kind && id == selected.SourceId ? selected : null;
            if (kind == "Gear" && DriftAfterRead && ++gearReads > 1) source = null;
            return source is not null;
        }
        public bool TryResolveSheetNamedSource(string kind, string identity, out CharacterSheetOwnerSource? source)
        { source = !Ambiguous && kind == selected.Kind && identity == selected.Name ? selected : null; return source is not null; }
        public bool TryResolveSheetWareGrade(string kind, string name, out CharacterSheetOwnerSource? source)
        { source = null; return false; }
        public void ReplaceSelection(string field, string value)
        { var xml = XElement.Parse(selected.SourceXml); xml.SetElementValue(field, value); selected = selected with { SourceXml = xml.ToString() }; }
    }
}
