using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void QualityArms4777_stock_ambidextrous_sheet_accepts_the_creation_copy_count_without_rewriting_source()
    {
        using var fixture = new QualityArmsFixture4777();
        fixture.SetCopies(0);
        var ordinary = fixture.Read();
        Assert.IsNull(ordinary.UnavailableReason);
        fixture.SetCopies(1);
        string before = fixture.Xml;
        string sourceBefore = File.ReadAllText(fixture.QualityPath);
        Assert.AreEqual("{arm} - 1", XElement.Parse(fixture.SourceXml).Element("limit")!.Value);
        Assert.HasCount(1, fixture.Character.Element("qualities")!.Elements().ToArray());
        var improvement = fixture.Character.Element("improvements")!.Elements().Single();
        Assert.AreEqual("Ambidextrous", improvement.Element("improvementttype")!.Value);
        Assert.AreEqual(fixture.Character.Element("qualities")!.Elements().Single().Element("guid")!.Value,
            improvement.Element("sourcename")!.Value);

        var actual = fixture.Read();
        Assert.IsNull(actual.UnavailableReason, actual.UnavailableReason);
        Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(actual.AuthorityDigest));
        CollectionAssert.AreEqual(ordinary.Attributes.ToArray(), actual.Attributes.ToArray());
        Assert.AreEqual(actual.AuthorityDigest, fixture.Read().AuthorityDigest,
            "A fresh source resolver must reproduce the accepted sheet.");
        Assert.AreEqual(before, fixture.Xml);
        Assert.AreEqual(sourceBefore, File.ReadAllText(fixture.QualityPath));
    }

    [TestMethod]
    [DataRow(2)]
    [DataRow(3)]
    public void QualityArms4777_stock_ambidextrous_refuses_too_many_distinct_saved_owners(int copies)
    {
        using var fixture = new QualityArmsFixture4777();
        fixture.SetCopies(copies);
        var ids = fixture.Character.Element("qualities")!.Elements()
            .Select(row => row.Element("guid")!.Value).ToArray();
        Assert.HasCount(copies, ids.Distinct().ToArray());
        Assert.HasCount(copies, fixture.Character.Element("improvements")!.Elements().ToArray());
        AssertUnavailableQualityArms4777(fixture);
    }

    [TestMethod]
    [DataRow("{arm} + 1")]
    [DataRow("{leg} - 1")]
    [DataRow("{arm} - 1 + 100")]
    [DataRow("{arm} - 1 or true()")]
    public void QualityArms4777_sheet_refuses_unsupported_source_limit_expressions(string expression)
    {
        using var fixture = new QualityArmsFixture4777();
        fixture.SetLimit(expression);
        AssertUnavailableQualityArms4777(fixture);
    }

    [TestMethod]
    public void QualityArms4777_an_unowned_saved_limb_effect_cannot_authorize_extra_copies()
    {
        using var fixture = new QualityArmsFixture4777();
        fixture.SetCopies(2);
        var forged = new XElement(fixture.Character.Element("improvements")!.Elements().First());
        forged.SetElementValue("improvementttype", "AddLimb");
        forged.SetElementValue("improvedname", "arm");
        forged.SetElementValue("val", "2");
        fixture.Character.Element("improvements")!.Add(forged);
        AssertUnavailableQualityArms4777(fixture);
    }

    [TestMethod]
    public void QualityArms4777_anatomy_support_does_not_relax_saved_bonus_reconciliation()
    {
        using var fixture = new QualityArmsFixture4777();
        fixture.Character.Element("qualities")!.Elements().Single().Element("bonus")!
            .Add(new XElement("armor", "100"));
        AssertUnavailableQualityArms4777(fixture);
    }

    [TestMethod]
    [DataRow(null, 1, true)]
    [DataRow(null, 2, false)]
    [DataRow("1", 1, true)]
    [DataRow("1", 2, false)]
    [DataRow("2", 2, true)]
    [DataRow("2", 3, false)]
    [DataRow("False", 3, true)]
    public void QualityArms4777_sheet_preserves_default_numeric_and_unlimited_copy_limits(
        string? limit, int copies, bool accepted)
    {
        using var fixture = new QualityArmsFixture4777();
        fixture.SetCopies(copies);
        fixture.SetLimit(limit);
        if (!accepted)
        {
            AssertUnavailableQualityArms4777(fixture);
            return;
        }
        string before = fixture.Xml;
        var actual = fixture.Read();
        Assert.IsNull(actual.UnavailableReason, actual.UnavailableReason);
        Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(actual.AuthorityDigest));
        Assert.AreEqual(before, fixture.Xml);
    }

    private static void AssertUnavailableQualityArms4777(QualityArmsFixture4777 fixture)
    {
        string before = fixture.Xml;
        var actual = fixture.Read();
        Assert.IsFalse(string.IsNullOrWhiteSpace(actual.UnavailableReason));
        Assert.IsNull(actual.AuthorityDigest);
        Assert.HasCount(0, actual.Attributes);
        Assert.AreEqual(before, fixture.Xml);
    }

    // Same shipped-source Karma sheet shape as CharacterSr5RangedTableTests.
    // These are read fixtures, not Creation completion or mutation authority.
    private sealed class QualityArmsFixture4777 : IDisposable
    {
        private static readonly Guid QualityId = Guid.Parse("68cfe94a-fa7e-4129-a9b9-b5d73e3ced99");
        private readonly string root;
        internal XElement Character { get; }
        internal string SourceXml { get; }
        internal string QualityPath => Path.Combine(root, "data", "qualities.xml");
        internal string Xml => Character.ToString(SaveOptions.DisableFormatting);

        internal QualityArmsFixture4777()
        {
            root = Directory.CreateTempSubdirectory("chummer-quality-arms4777-").FullName;
            Directory.CreateDirectory(Path.Combine(root, "data"));
            string data = Path.Combine(CharacterCreationFinalizationServiceTests.ReadyContext.FindCoreRoot(), "Chummer", "data");
            foreach (string file in Directory.EnumerateFiles(data, "*.xml"))
                File.Copy(file, Path.Combine(root, "data", Path.GetFileName(file)));
            var human = XDocument.Load(Path.Combine(root, "data", "metatypes.xml"))
                .Root!.Element("metatypes")!.Elements("metatype").Single(row => row.Element("name")?.Value == "Human");
            SourceXml = XDocument.Load(QualityPath).Root!.Element("qualities")!.Elements("quality")
                .Single(row => row.Element("id")?.Value == QualityId.ToString("D")).ToString(SaveOptions.DisableFormatting);
            var perception = XDocument.Load(Path.Combine(root, "data", "skills.xml"))
                .Root!.Element("skills")!.Elements("skill").Single(row => row.Element("name")?.Value == "Perception");
            Character = new XElement("character", new XElement("gameedition", "SR5"),
                new XElement("settings", CharacterCreationBootstrapProfiles.KarmaSettingsProfileId),
                new XElement("buildmethod", CharacterCreationBuildMethods.Karma), new XElement("created", true),
                new XElement("metatype", "Human"), new XElement("metatypeguid", human.Element("id")!.Value),
                new XElement("physicalcmfilled", 0), new XElement("stuncmfilled", 0),
                new XElement("attributes", new[] { "BOD", "AGI", "REA", "STR", "CHA", "INT", "LOG", "WIL", "EDG" }
                    .Select(name => new XElement("attribute", new XElement("name", name),
                        new XElement("base", 3), new XElement("karma", 0),
                        new XElement("metatypemin", human.Element(name.ToLowerInvariant() + "min")!.Value),
                        new XElement("metatypemax", human.Element(name.ToLowerInvariant() + "max")!.Value),
                        new XElement("metatypeaugmax", human.Element(name.ToLowerInvariant() + "aug")!.Value)))),
                new XElement("newskills", new XElement("skills", new XElement("skill",
                    new XElement("guid", "fa30e5b3-5d1f-48f6-8d15-10fbd7884777"),
                    new XElement("suid", perception.Element("id")!.Value), new XElement("name", "Perception"),
                    new XElement("isknowledge", false), new XElement("base", 4), new XElement("karma", 0)))),
                new XElement("qualities"), new XElement("improvements"));
            SetCopies(1);
        }

        internal void SetCopies(int copies)
        {
            Character.Element("qualities")!.RemoveNodes();
            Character.Element("improvements")!.RemoveNodes();
            for (int index = 0; index < copies; index++)
            {
                string digest = CharacterCreationFinalizationDigest.ComputeUtf8($"quality-arms4777-{index}");
                var selection = new CharacterCreationQualitySelection(
                    $"quality:{QualityId:D}:rating:1", QualityId, QualityId.ToString("D"), "Ambidextrous",
                    CharacterCreationQualityType.Positive, 1, 4, false, true, true, false, null, null,
                    [$"qualities.xml#quality:{QualityId:D}"], SourceXml,
                    CharacterCreationQualitiesRules.ComputeSourceNodeDigest(SourceXml), digest);
                Assert.IsTrue(CharacterCreationLegacySourceProjector.TryBuildQualityGraph(
                    selection, digest, out var qualities, out var improvements, 2));
                Character.Element("qualities")!.Add(qualities);
                Character.Element("improvements")!.Add(improvements);
            }
        }

        internal void SetLimit(string? limit)
        {
            var document = XDocument.Load(QualityPath);
            document.Root!.Element("qualities")!.Elements("quality")
                .Single(row => row.Element("id")?.Value == QualityId.ToString("D")).SetElementValue("limit", limit);
            document.Save(QualityPath);
        }

        internal CharacterSheetDerivedSection Read() => CharacterSheetDerivedQuery.Parse(Xml,
            new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null)));

        public void Dispose() => Directory.Delete(root, recursive: true);
    }
}
