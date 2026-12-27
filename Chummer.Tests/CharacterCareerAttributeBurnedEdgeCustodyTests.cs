using System.Globalization;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces.TypedWizard;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCareerAttributeBurnedEdgeCustodyTests
{
    private static readonly CharacterWorkspaceId WorkspaceId = new("burned-edge-custody");

    [TestMethod]
    [DataRow(true, false, "", true)]
    [DataRow(true, false, "career", true)]
    [DataRow(false, false, "career", false)]
    [DataRow(true, true, "career", false)]
    [DataRow(true, false, "create", false)]
    [DataRow(true, false, "Career", false)]
    [DataRow(true, false, " career ", false)]
    [DataRow(true, false, null, false)]
    public void Career_activity_uses_exact_parsed_flags_and_condition(
        bool enabled, bool addToRating, string? condition, bool expected)
        => Assert.AreEqual(expected,
            CharacterCareerAttributeAdvanceRules.IsCareerActiveImprovement(enabled, addToRating, condition));

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(4)]
    public void Repair_and_cold_reopened_correction_preserve_inactive_and_unrelated_content(int burns)
    {
        string original = CharacterXml(burns);
        var (facts, _) = CareerAttributeAdvanceEditorProjector.ProjectFacts(
            original, null, true, out XDocument projectedDocument, new Sources());
        var edge = facts.Single(value => value.Quote.Identity.Abbreviation == "EDG");
        XElement[] savedBurns = projectedDocument.Root!.Element("improvements")!
            .Elements("improvement").Where(row => IsTagged(row, "active-")).ToArray();
        Assert.AreEqual(burns == 1 ? 1 : 2, savedBurns.Length);
        Assert.AreEqual(savedBurns.Length, edge.BurnedEdgeImprovements.Count);
        for (int index = 0; index < savedBurns.Length; index++)
            Assert.AreSame(savedBurns[index], edge.BurnedEdgeImprovements[index]);
        Assert.AreEqual(burns, edge.Quote.BurnedEdgePoints);
        Assert.IsTrue(edge.Quote.RepairsBurnedEdge);
        Assert.IsTrue(edge.Quote.CanAdvance);

        CareerAttributeAdvanceMutationResult applied = CareerAttributeAdvanceMutation.Apply(
            original, Advance(edge.Quote), null, new Sources());
        AssertCustody(original, applied.Xml, burns - 1);
        var after = Edge(applied.Xml);
        Assert.AreEqual(edge.Quote.TargetValue, after.EffectiveValue);
        Assert.AreEqual(edge.Quote.KarmaPoints, after.KarmaPoints);
        Assert.AreEqual(100 - edge.Quote.KarmaCost, after.AvailableKarma);
        Assert.AreEqual(burns, applied.Receipt.BurnedEdgePointsBefore);
        Assert.AreEqual(burns - 1, applied.Receipt.BurnedEdgePointsAfter);
        Assert.IsTrue(CharacterCareerAttributeAdvanceRules.IsCoherent(applied.Receipt));
        Assert.AreEqual(1, XDocument.Parse(applied.Xml).Root!.Element("expenses")!.Elements("expense").Count());

        // Recreate the projector and source resolver from saved bytes. Correction
        // uses the recovered receipt, not the in-memory result of Apply.
        string directory = Path.Combine(Path.GetTempPath(), "chummer-edge-custody-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "runner.chum5");
            File.WriteAllText(path, applied.Xml);
            string reopenedXml = File.ReadAllText(path);
            var reopened = Project(reopenedXml, 2);
            Assert.AreEqual(0, reopened.OmittedReceiptCount);
            CharacterCareerAttributeAdvanceReceipt recovered = reopened.RecoverableReceipts.Single();
            Assert.AreEqual(applied.Receipt, recovered);
            var correctionRequest = Correction(recovered);
            CareerAttributeCorrectionMutationResult corrected = CareerAttributeAdvanceMutation.Correct(
                reopenedXml, correctionRequest, null, new Sources());
            AssertCustody(original, corrected.Xml, burns);
            Assert.IsTrue(CharacterCareerAttributeAdvanceRules.IsCoherent(corrected.Correction));
            var restored = Edge(corrected.Xml);
            Assert.AreEqual(edge.Quote.EffectiveValue, restored.EffectiveValue);
            Assert.AreEqual(edge.Quote.KarmaPoints, restored.KarmaPoints);
            Assert.AreEqual(100, restored.AvailableKarma);
            Assert.AreEqual(burns, restored.BurnedEdgePoints);
            Assert.AreEqual(0, XDocument.Parse(corrected.Xml).Root!.Element("expenses")!.Elements("expense").Count());
            Assert.AreEqual(0, Project(corrected.Xml, 3).RecoverableReceipts.Count);
            Assert.ThrowsExactly<InvalidOperationException>(() => CareerAttributeAdvanceMutation.Correct(
                corrected.Xml, correctionRequest with { ExpectedContentRevision = 3 }, null, new Sources()));

            File.WriteAllText(path, corrected.Xml);
            AssertCustody(original, File.ReadAllText(path), burns);
            Assert.AreEqual(burns, Edge(File.ReadAllText(path)).BurnedEdgePoints);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    [DataRow("mixed-effect")]
    [DataRow("wrong-target")]
    [DataRow("duplicate-enabled")]
    [DataRow("invalid-enabled")]
    public void Malformed_active_burn_cannot_be_silently_removed_by_repair_or_correction(string defect)
    {
        string original = CharacterXml(2);
        var request = Advance(Edge(original));
        string malformed = DamageActiveBurn(original, defect);
        Assert.IsFalse(Project(malformed, 1).Attributes.Any(quote => quote.Identity.Abbreviation == "EDG"));
        Assert.ThrowsExactly<InvalidOperationException>(() => CareerAttributeAdvanceMutation.Apply(
            malformed, request, null, new Sources()));

        var applied = CareerAttributeAdvanceMutation.Apply(original, request, null, new Sources());
        string damagedAfterRepair = DamageActiveBurn(applied.Xml, defect);
        Assert.AreEqual(0, Project(damagedAfterRepair, 2).RecoverableReceipts.Count);
        Assert.ThrowsExactly<InvalidOperationException>(() => CareerAttributeAdvanceMutation.Correct(
            damagedAfterRepair, Correction(applied.Receipt), null, new Sources()));
    }

    [TestMethod]
    public void Stale_review_and_missing_confirmation_cannot_replace_burn_authority()
    {
        string original = CharacterXml(1);
        var request = Advance(Edge(original));
        XElement changed = XElement.Parse(original);
        changed.Element("improvements")!.Elements("improvement")
            .Single(row => (string?)row.Attribute("custody") == "keep-disabled")
            .Element("notes")!.Value = "Dormant authority changed after review";
        Assert.ThrowsExactly<InvalidOperationException>(() => CareerAttributeAdvanceMutation.Apply(
            changed.ToString(SaveOptions.DisableFormatting), request, null, new Sources()));
        Assert.ThrowsExactly<InvalidOperationException>(() => CareerAttributeAdvanceMutation.Apply(
            original, request with { Confirmed = false }, null, new Sources()));
        var applied = CareerAttributeAdvanceMutation.Apply(original, request, null, new Sources());
        Assert.ThrowsExactly<InvalidOperationException>(() => CareerAttributeAdvanceMutation.Correct(
            applied.Xml, Correction(applied.Receipt) with { Confirmed = false }, null, new Sources()));
    }

    private static CareerAttributeAdvanceEditorState Project(string xml, long revision)
        => CareerAttributeAdvanceEditorProjector.Project(xml, WorkspaceId, revision, null, new Sources());

    private static CharacterCareerAttributeAdvanceQuote Edge(string xml)
        => Project(xml, 1).Attributes.Single(quote => quote.Identity.Abbreviation == "EDG");

    private static CareerAttributeAdvanceRequest Advance(CharacterCareerAttributeAdvanceQuote quote)
        => new(WorkspaceId, 1, quote, quote.LogicalRevision, quote.SourceRevision, quote.RuleDigest,
            true, Guid.NewGuid(), new DateTime(2081, 5, 12, 14, 30, 0));

    private static CareerAttributeCorrectionRequest Correction(CharacterCareerAttributeAdvanceReceipt receipt)
        => new(WorkspaceId, 2, receipt, receipt.ReceiptDigest, true, Guid.NewGuid(), "Correct Edge repair");

    private static string CharacterXml(int burns)
    {
        XElement disabled = Improvement("keep-disabled", -7);
        disabled.SetElementValue("enabled", "False");
        disabled.SetElementValue("min", "inactive payload must remain untouched");
        XElement addToRating = Improvement("keep-add-to-rating", -5);
        addToRating.SetElementValue("addtorating", "True");
        XElement creation = Improvement("keep-creation", -3);
        creation.SetElementValue("condition", "create");
        XElement differentCase = Improvement("keep-case", -2);
        differentCase.SetElementValue("condition", "Career");
        XElement unrelated = Improvement("keep-unrelated", 0);
        unrelated.SetElementValue("improvementsource", "Armor");
        unrelated.SetElementValue("improvementttype", "Armor");
        unrelated.SetElementValue("improvedname", "BOD");
        XElement sameTarget = Improvement("keep-edge-quality", 1);
        sameTarget.SetElementValue("improvementsource", "Quality");
        XElement firstBurn = Improvement("active-first", -1);
        // Missing and blank optional fields retain their existing defaults.
        firstBurn.Element("enabled")!.Remove();
        firstBurn.Element("addtorating")!.Value = " ";
        firstBurn.Element("condition")!.Remove();
        XElement improvements = new("improvements", new XAttribute("extension", "retain"),
            disabled, firstBurn, addToRating, new XComment("retain improvement annotation"),
            creation, unrelated, differentCase, sameTarget,
            new XElement("extension", new XAttribute("id", "opaque"), new XCData("unrelated <payload>")));
        if (burns > 1)
        {
            XElement secondBurn = Improvement("active-second", -1, burns - 1);
            secondBurn.SetElementValue("enabled", "1");
            secondBurn.SetElementValue("addtorating", "0");
            secondBurn.SetElementValue("condition", " career ");
            improvements.Add(secondBurn);
        }
        return new XElement("character", new XAttribute("extension", "retain"),
            new XElement("created", "True"), new XElement("settings", "edge-custody"),
            new XElement("karma", 100), new XElement("magenabled", "False"),
            new XElement("resenabled", "False"), new XElement("adept", "False"),
            new XElement("magician", "False"),
            new XElement("attributes", new XElement("attribute",
                new XElement("name", "EDG"), new XElement("base", 3), new XElement("karma", 1),
                new XElement("metatypemin", 1), new XElement("metatypemax", 6),
                new XElement("metatypeaugmax", 9), new XElement("totalvalue", 4 + Math.Max(2 - burns, 0)))),
            improvements, new XElement("expenses"),
            new XElement("inventory", new XAttribute("id", "unrelated"), new XElement("item", "keep")),
            new XElement("notes", new XCData("Keep notes <exactly> & safely")))
            .ToString(SaveOptions.DisableFormatting);
    }

    private static XElement Improvement(string custody, int minimum, int rating = 1)
        => new("improvement", new XAttribute("custody", custody),
            new XElement("improvementsource", "BurnedEdge"), new XElement("improvementttype", "Attribute"),
            new XElement("improvedname", "EDG"), new XElement("min", minimum), new XElement("max", 0),
            new XElement("aug", 0), new XElement("augmax", 0), new XElement("val", 0),
            new XElement("rating", rating), new XElement("enabled", "True"),
            new XElement("addtorating", "False"), new XElement("condition", ""),
            new XElement("notes", new XCData("Preserve " + custody + " <metadata>")));

    private static bool IsTagged(XElement row, string prefix)
        => ((string?)row.Attribute("custody"))?.StartsWith(prefix, StringComparison.Ordinal) == true;

    private static string[] ProtectedNodes(XElement improvements)
        => improvements.Nodes().Where(node => node is not XElement row
                || row.Name != "improvement" || IsTagged(row, "keep-"))
            .Select(node => node.ToString(SaveOptions.DisableFormatting)).ToArray();

    private static void AssertCustody(string original, string changed, int remaining)
    {
        XElement before = XElement.Parse(original, LoadOptions.PreserveWhitespace);
        XElement after = XElement.Parse(changed, LoadOptions.PreserveWhitespace);
        XElement improvements = after.Element("improvements")!;
        CollectionAssert.AreEqual(ProtectedNodes(before.Element("improvements")!), ProtectedNodes(improvements));
        Assert.AreEqual("retain", (string?)after.Attribute("extension"));
        Assert.AreEqual("retain", (string?)improvements.Attribute("extension"));
        Assert.IsTrue(XNode.DeepEquals(before.Element("inventory"), after.Element("inventory")));
        Assert.IsTrue(XNode.DeepEquals(before.Element("notes"), after.Element("notes")));
        Assert.IsFalse(improvements.Elements("improvement").Any(row => IsTagged(row, "active-")));
        XElement[] replacements = improvements.Elements("improvement").Where(row => !IsTagged(row, "keep-")).ToArray();
        Assert.AreEqual(remaining == 0 ? 0 : 1, replacements.Length);
        if (remaining > 0)
        {
            XElement burn = replacements.Single();
            Assert.AreEqual("BurnedEdge", burn.Element("improvementsource")!.Value);
            Assert.AreEqual("Attribute", burn.Element("improvementttype")!.Value);
            Assert.AreEqual("EDG", burn.Element("improvedname")!.Value);
            Assert.AreEqual((-remaining).ToString(CultureInfo.InvariantCulture), burn.Element("min")!.Value);
            Assert.AreEqual("1", burn.Element("rating")!.Value);
        }
    }

    private static string DamageActiveBurn(string xml, string defect)
    {
        XElement root = XElement.Parse(xml, LoadOptions.PreserveWhitespace);
        XElement burn = root.Element("improvements")!.Elements("improvement")
            .First(row => !IsTagged(row, "keep-"));
        switch (defect)
        {
            case "mixed-effect": burn.SetElementValue("aug", 1); break;
            case "wrong-target": burn.SetElementValue("improvedname", "BOD"); break;
            case "duplicate-enabled": burn.Add(new XElement("enabled", "True"), new XElement("enabled", "True")); break;
            case "invalid-enabled": burn.SetElementValue("enabled", "invalid"); break;
            default: throw new ArgumentOutOfRangeException(nameof(defect));
        }
        return root.ToString(SaveOptions.DisableFormatting);
    }

    private sealed class Sources : ICharacterSourceDataResolver, ICharacterSourceDataContext
    {
        public ICharacterSourceDataContext TryCreateContext(string characterXml) => this;

        public bool TryResolveCareerSettingsProfile(out string settingsXml, out string authorityState)
        {
            settingsXml = "<settings><id>edge-custody</id><karmacost><karmaattribute>5</karmaattribute></karmacost></settings>";
            authorityState = "burned-edge-custody-profile-v1";
            return true;
        }

        public bool TryResolveCyberwareGradeDeviceRating(string gradeName, string improvementSource, out int deviceRating)
            => throw new NotSupportedException();

        public bool TryResolveVehicleModBonuses(string sourceId, string name, out CharacterVehicleModSourceBonuses bonuses)
            => throw new NotSupportedException();
    }
}
