using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow(CharacterCareerQualityOperation.RemoveLevel)]
    [DataRow(CharacterCareerQualityOperation.RemoveAllLevels)]
    public void QualityGridCareer_saved_ambidextrous_reaches_catalog_execution_and_removal_preview(
        CharacterCareerQualityOperation operation)
    {
        using var fixture = CreateQualityGridCareerFixture();
        string before = fixture.Xml;
        string qualitySourceBefore = File.ReadAllText(fixture.QualityPath);
        string lifestyleSourceBefore = File.ReadAllText(QualityGridDataPath(fixture));
        ObserveQualityGridCareer(fixture, (current, resolution, source) =>
        {
            var identity = QualityGridCareerIdentity(fixture);
            var owners = ReadQualityGridCareerOwners(current, source);
            Assert.IsTrue(source.TryResolveCareerQualityAnatomySources(out var anatomy));
            Assert.IsNotNull(anatomy);
            string canonical = XElement.Parse(current.CharacterXml).ToString(SaveOptions.DisableFormatting);
            Assert.IsFalse(CharacterCreationLegacySourceProjector.TryResolveCareerArmCount(canonical, anatomy, out _),
                "The actual lifestyle must reach the complete owner proof, not the legacy anatomy shortcut.");
            Assert.IsTrue(owners.TryReadReconciledQualityAnatomy(current, source, canonical, anatomy,
                identity.SourceId, identity.InternalId, out int arms, out int copies));
            Assert.AreEqual(2, arms);
            Assert.AreEqual(1, copies);

            var catalog = resolution.ValidateCurrentRuleCatalog(current, CharacterCurrentRuleDomain.Qualities);
            Assert.IsNotNull(catalog, "The retained qualities consumer must compile the complete saved graph.");
            Assert.IsTrue(catalog.IsComplete);
            Assert.IsTrue(resolution.HasValidatedCurrentRuleCatalog(current, catalog));
            var entry = catalog.Entries.Single(row => XElement.Parse(row.Xml).Element("id")?.Value == identity.SourceId.ToString("D"));
            Assert.AreEqual(CharacterCurrentRuleEntryState.AvailableNotSelected, entry.State, entry.UnavailableReason);
            var executed = resolution.ExecuteCurrentRuleDomain(current, catalog);
            Assert.IsNotNull(executed);
            Assert.IsTrue(executed.IsComplete);
            Assert.IsTrue(resolution.HasExecutedCurrentRuleDomain(current, catalog, executed));
            CollectionAssert.Contains(executed.SelectedKeys.ToArray(), entry.Key);

            // These are the real quote gate and graph preview used by QuoteCareerQuality.
            // A domain observation does not fabricate an all-domain admission or a save authority.
            Assert.IsTrue(CharacterCurrentRuleEnvironmentConsumers.CanQuoteCurrentOrdinaryQuality1965(
                current, source, identity, operation, out int? selectedArms));
            Assert.AreEqual(2, selectedArms);
            Assert.IsTrue(source.TryResolveCareerQualitySource(identity.SourceId, out var item));
            Assert.IsNotNull(item);
            Assert.IsTrue(CharacterCareerQualityGraph.TryProject(current.CharacterXml, item, identity,
                operation, selectedArms, out var preview, importedCareerEffects5698: true));
            Assert.IsNotNull(preview);
            Assert.HasCount(1, preview.InstancesBefore);
            Assert.AreEqual(identity, preview.InstancesBefore.Single().Identity);
            Assert.IsTrue(source.TryResolveCareerQualitySettings(out var settings, out _));
            Assert.IsTrue(CharacterCareerQualityRules.TryCalculateOrdinaryCurrentPrice(operation,
                preview.Definition, settings, preview.InstancesBefore.Length, out int cost, out int delta));
            Assert.AreEqual(0, cost, "Ordinary positive-quality removal does not invent a refund.");
            Assert.AreEqual(0, delta);

            var projected = XElement.Parse(preview.QualityGraphXml);
            Assert.IsFalse(projected.Element("qualities")!.Elements().Any());
            Assert.IsFalse(projected.Element("improvements")!.Elements().Any());
            Assert.IsTrue(XNode.DeepEquals(XElement.Parse(before).Element("lifestyles"), projected.Element("lifestyles")),
                "Removing the quality must preserve the Street owner and its generated Public Grid.");
        });
        Assert.AreEqual(before, fixture.Xml);
        Assert.AreEqual(qualitySourceBefore, File.ReadAllText(fixture.QualityPath));
        Assert.AreEqual(lifestyleSourceBefore, File.ReadAllText(QualityGridDataPath(fixture)));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void QualityGridCareer_removal_proof_cannot_transfer_to_another_owner_or_item(bool changeOwner)
    {
        using var fixture = CreateQualityGridCareerFixture();
        ObserveQualityGridCareer(fixture, (current, resolution, source) =>
        {
            var identity = QualityGridCareerIdentity(fixture);
            var owners = ReadQualityGridCareerOwners(current, source);
            Assert.IsTrue(source.TryResolveCareerQualityAnatomySources(out var anatomy));
            Assert.IsNotNull(anatomy);
            string canonical = XElement.Parse(current.CharacterXml).ToString(SaveOptions.DisableFormatting);
            Assert.IsTrue(owners.TryReadReconciledQualityAnatomy(current, source, canonical, anatomy,
                identity.SourceId, identity.InternalId, out _, out _));
            var mismatched = new CharacterCareerQualityIdentity(
                changeOwner ? Guid.Parse("e22c6823-6ebc-4085-981b-c7a72ba11531") : identity.InternalId,
                changeOwner ? identity.SourceId : QualityGridSourceId);
            Assert.IsFalse(owners.TryReadReconciledQualityAnatomy(current, source, canonical, anatomy,
                mismatched.SourceId, mismatched.InternalId, out int arms, out int copies));
            Assert.AreEqual(0, arms);
            Assert.AreEqual(0, copies);
            if (changeOwner)
            {
                Assert.IsFalse(CharacterCurrentRuleEnvironmentConsumers.CanQuoteCurrentOrdinaryQuality1965(
                    current, source, mismatched, CharacterCareerQualityOperation.RemoveLevel, out int? selectedArms));
                Assert.IsNull(selectedArms);
            }
            Assert.IsTrue(source.TryResolveCareerQualitySource(identity.SourceId, out var item));
            Assert.IsNotNull(item);
            Assert.IsFalse(CharacterCareerQualityGraph.TryProject(current.CharacterXml, item, mismatched,
                CharacterCareerQualityOperation.RemoveLevel, 2, out _, importedCareerEffects5698: true),
                "Even a caller-supplied count cannot substitute for the saved owner/item identity.");
        });
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public void QualityGridCareer_acquisition_cannot_borrow_a_saved_owner_count(int copies)
    {
        using var fixture = CreateQualityGridCareerFixture();
        var savedIdentity = QualityGridCareerIdentity(fixture);
        fixture.SetCopies(copies);
        ObserveQualityGridCareer(fixture, (current, resolution, source) =>
        {
            var owners = ReadQualityGridCareerOwners(current, source);
            Assert.IsTrue(source.TryResolveCareerQualityAnatomySources(out var anatomy));
            Assert.IsNotNull(anatomy);
            var acquisition = new CharacterCareerQualityIdentity(
                Guid.Parse("493c23ba-71a7-4e16-ac63-fc2230305449"), savedIdentity.SourceId);
            Assert.IsFalse(owners.TryReadReconciledQualityAnatomy(current, source,
                XElement.Parse(current.CharacterXml).ToString(SaveOptions.DisableFormatting), anatomy,
                acquisition.SourceId, acquisition.InternalId, out int arms, out int selectedCopies));
            Assert.AreEqual(0, arms);
            Assert.AreEqual(0, selectedCopies);

            var catalog = resolution.ValidateCurrentRuleCatalog(current, CharacterCurrentRuleDomain.Qualities);
            Assert.IsNotNull(catalog);
            var entry = catalog.Entries.Single(row => XElement.Parse(row.Xml).Element("id")?.Value == acquisition.SourceId.ToString("D"));
            Assert.AreEqual(copies == 0 ? CharacterCurrentRuleEntryState.Unavailable
                : CharacterCurrentRuleEntryState.AvailableNotSelected, entry.State);
            // Availability with an existing owner permits a removal observation only.
            // Keep the old acquisition gate: it supplies no selected-owner arm count.
            CharacterCurrentRuleEnvironmentConsumers.CanQuoteCurrentOrdinaryQuality1965(current, source,
                acquisition, CharacterCareerQualityOperation.AcquireLevel, out int? selectedArms);
            Assert.IsNull(selectedArms);
            Assert.IsTrue(source.TryResolveCareerQualitySource(acquisition.SourceId, out var item));
            Assert.IsNotNull(item);
            Assert.IsFalse(CharacterCareerQualityGraph.TryProject(current.CharacterXml, item, acquisition,
                CharacterCareerQualityOperation.AcquireLevel, selectedArms, out _, importedCareerEffects5698: true));
        });
    }

    [TestMethod]
    public void QualityGridCareer_fabricated_second_owner_refuses_catalog_and_removal()
    {
        using var fixture = CreateQualityGridCareerFixture();
        ObserveQualityGridCareer(fixture, (current, _, source) => ReadQualityGridCareerOwners(current, source));
        // Generate two separately identified, source-backed native instances and effects.
        // Valid serialization does not permit two copies on a two-armed Human.
        fixture.SetCopies(2);
        string before = fixture.Xml;
        ObserveQualityGridCareer(fixture, (current, resolution, source) =>
        {
            var read = CharacterSheetDerivedQuery.ParseImportedCareerForEvaluation6371(current, source, current.RetainedEvaluation2764);
            Assert.IsNotNull(read.Sheet.UnavailableReason);
            Assert.IsNull(read.Owners);
            Assert.IsNull(resolution.ValidateCurrentRuleCatalog(current, CharacterCurrentRuleDomain.Qualities));
            var first = fixture.Character.Element("qualities")!.Elements().First();
            var identity = new CharacterCareerQualityIdentity(Guid.Parse(first.Element("guid")!.Value),
                Guid.Parse(first.Element("sourceid")!.Value));
            Assert.IsFalse(CharacterCurrentRuleEnvironmentConsumers.CanQuoteCurrentOrdinaryQuality1965(current, source,
                identity, CharacterCareerQualityOperation.RemoveLevel, out int? arms));
            Assert.IsNull(arms);
        });
        Assert.AreEqual(before, fixture.Xml);
    }

    [TestMethod]
    public void QualityGridCareer_source_drift_requires_a_fresh_proof_and_preserves_retained_sources()
    {
        using var fixture = CreateQualityGridCareerFixture();
        string before = fixture.Xml;
        ObserveQualityGridCareer(fixture, (current, resolution, source) =>
        {
            ReadQualityGridCareerOwners(current, source);
            var catalog = resolution.ValidateCurrentRuleCatalog(current, CharacterCurrentRuleDomain.Qualities);
            Assert.IsNotNull(catalog);
            // This changes only QualityArms4777's temporary source copy, never shipped data.
            fixture.SetLimit("{arm} + 1");
            var retained = resolution.ValidateCurrentRuleCatalog(current, CharacterCurrentRuleDomain.Qualities);
            Assert.IsNotNull(retained);
            Assert.AreEqual(catalog.ContentDigest, retained.ContentDigest,
                "A retained capture must not reread the changed ambient file.");
        });
        ObserveQualityGridCareer(fixture, (current, resolution, source) =>
        {
            var identity = QualityGridCareerIdentity(fixture);
            Assert.IsTrue(source.TryResolveCareerQualitySource(identity.SourceId, out var item));
            Assert.IsNotNull(item);
            Assert.AreEqual("{arm} + 1", XElement.Parse(item.RawSourceXml).Element("limit")!.Value);
            var read = CharacterSheetDerivedQuery.ParseImportedCareerForEvaluation6371(current, source, current.RetainedEvaluation2764);
            Assert.IsNotNull(read.Sheet.UnavailableReason);
            Assert.IsNull(read.Owners);
            Assert.IsNull(resolution.ValidateCurrentRuleCatalog(current, CharacterCurrentRuleDomain.Qualities));
            Assert.IsFalse(CharacterCurrentRuleEnvironmentConsumers.CanQuoteCurrentOrdinaryQuality1965(current, source,
                identity, CharacterCareerQualityOperation.RemoveLevel, out _));
        });
        Assert.AreEqual(before, fixture.Xml);
    }

    private static QualityArmsFixture4777 CreateQualityGridCareerFixture()
    {
        var fixture = new QualityArmsFixture4777();
        try
        {
            // The shipped all-sources Priority profile admits an imported mundane
            // Career sheet. No native completion receipts or settings are invented.
            var profiles = XDocument.Load(Path.Combine(Path.GetDirectoryName(fixture.QualityPath)!, "settings-all-sources.xml"));
            var priority = profiles.Descendants("setting")
                .Single(row => row.Element("buildmethod")?.Value == CharacterCreationBuildMethods.Priority);
            fixture.Character.SetElementValue("buildmethod", CharacterCreationBuildMethods.Priority);
            fixture.Character.SetElementValue("settings", priority.Element("id")!.Value);
            fixture.Character.SetElementValue("karma", 20);
            var street = AddQualityGridLifestyle(fixture);
            Assert.AreEqual("Street", street.Element("baselifestyle")!.Value);
            var grid = street.Element("lifestylequalities")!.Elements().Single();
            Assert.AreEqual(QualityGridSourceId.ToString("D"), grid.Element("sourceid")!.Value);
            Assert.AreEqual("Public Grid", grid.Element("extra")!.Value);
            Assert.AreEqual("BuiltIn", grid.Element("lifestylequalitysource")!.Value);
            Assert.IsTrue(bool.Parse(grid.Element("isfreegrid")!.Value));
            return fixture;
        }
        catch { fixture.Dispose(); throw; }
    }

    private static CharacterCareerQualityIdentity QualityGridCareerIdentity(QualityArmsFixture4777 fixture)
    {
        var quality = fixture.Character.Element("qualities")!.Elements().Single();
        return new(Guid.Parse(quality.Element("guid")!.Value), Guid.Parse(quality.Element("sourceid")!.Value));
    }

    private static CharacterSheetOwnerGraph ReadQualityGridCareerOwners(
        CharacterCurrentRuleEnvironmentContext current, ICharacterSourceDataContext source)
    {
        var read = CharacterSheetDerivedQuery.ParseImportedCareerForEvaluation6371(current, source, current.RetainedEvaluation2764);
        Assert.IsNull(read.Sheet.UnavailableReason, read.Sheet.UnavailableReason);
        Assert.IsNull(read.Sheet.DefenseUnavailableReason, read.Sheet.DefenseUnavailableReason);
        Assert.IsTrue(read.IsCurrent);
        Assert.IsNotNull(read.Owners);
        return read.Owners;
    }

    private static void ObserveQualityGridCareer(QualityArmsFixture4777 fixture,
        Action<CharacterCurrentRuleEnvironmentContext, CharacterCreationRuleSourceResolution, ICharacterSourceDataContext> assertion)
    {
        var resolver = (ICharacterCreationRuleSourceCapture)QualityLoadResolver4798(fixture);
        Assert.IsTrue(resolver.TryCaptureChummer5aRuleSources(fixture.Xml, Chummer5aLegacyImportCompatibility.ProfileV2,
            out var capture, out _), "The fixture requires a genuine retained stock-source capture.");
        Assert.IsNotNull(capture);
        var stored = new WorkspaceStoredDocument(new CharacterWorkspaceId("quality-grid-career"),
            new WorkspaceDocument(fixture.Xml, "sr5"), 1, 1, DateTimeOffset.UnixEpoch);
        var current = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(stored, capture,
            new XmlCharacterFileQueries(new CharacterFileService()));
        Assert.IsNotNull(current);
        Assert.AreEqual(CharacterCurrentRuleStage.Career, current.Stage);
        Assert.AreEqual(CurrentCharacterRuleSourceSemantics.ProfileV9, current.SemanticsProfile);
        var resolution = capture.CreateCurrentEnvironmentResolution(current.SemanticsProfile, current.SemanticsFingerprint);
        Assert.IsNotNull(resolution);
        Assert.IsInstanceOfType<IRetainedCurrentRuleEvaluationIssuer2764>(resolution);
        using var evaluation = ((IRetainedCurrentRuleEvaluationIssuer2764)resolution).BeginRetainedEvaluation2764(current);
        Assert.IsNotNull(evaluation, "Only the concrete retained issuer may lend the owner proof.");
        Assert.IsNotNull(current.RetainedEvaluation2764);
        using var scope = ((ICharacterSourceDataResolverOperationScopeFactory)resolution.Resolver).CreateOperationScope();
        var source = scope.TryCreateContext(current.CharacterXml);
        Assert.IsNotNull(source);
        assertion(current, resolution, source);
    }
}
