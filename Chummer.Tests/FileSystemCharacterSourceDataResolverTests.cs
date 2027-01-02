#nullable enable annotations

using System;
using System.IO;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Content;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class FileSystemCharacterSourceDataResolverTests
{
    [TestMethod]
    [DataRow(SettingsId)]
    [DataRow(CanonicalSumToTenSettingsId)]
    public void Rule_source_capture_uses_actual_canonical_saved_profile_and_reference_rows(string profileId)
    {
        string root = FindCoreRoot();
        var context = CreateContext(root, $"<character><settings>{profileId}</settings></character>")!;
        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryCaptureRuleSources(out var capture));
        Assert.AreEqual(profileId, capture.SettingsProfileId);
        XElement setting = XDocument.Load(Path.Combine(root, "Chummer", "data", "settings.xml"))
            .Descendants("setting").Single(row => row.Element("id")?.Value == profileId);
        CollectionAssert.AreEqual(setting.Element("books")!.Elements("book").Select(row => row.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            capture.EnabledSourcebooks.ToArray());
        XElement[] actual = XDocument.Parse(capture.EffectiveReferencesXml).Root!.Element("rules")!.Elements("rule").ToArray();
        XElement[] expected = XDocument.Load(Path.Combine(root, "Chummer", "data", "references.xml"))
            .Root!.Element("rules")!.Elements("rule").ToArray();
        Assert.HasCount(expected.Length, actual);
        for (int index = 0; index < expected.Length; index++)
            Assert.IsTrue(XNode.DeepEquals(expected[index], actual[index]), $"Reference row {index}");
        AssertRuleCaptureDigests(capture);
    }

    [TestMethod]
    [DataRow(ContentOverlayModes.ReplaceFile)]
    [DataRow(ContentOverlayModes.MergeCatalog)]
    public void Rule_source_capture_applies_overlay_then_only_saved_custom_profile_and_keeps_raw_digests_distinct(string overlayMode)
    {
        string root = CreateRuleCaptureFixture(custom: true);
        string overlayRoot = CreateTempDirectory();
        try
        {
            string overlayData = Path.Combine(overlayRoot, "data");
            Directory.CreateDirectory(overlayData);
            File.WriteAllText(Path.Combine(overlayData, overlayMode == ContentOverlayModes.ReplaceFile
                ? "references.xml" : "references.fragment.xml"), RuleCaptureXml(200));
            string selectedPath = Path.Combine(root, "customdata", "Selected", "override_references.xml");
            File.WriteAllText(selectedPath, RuleCaptureXml(201));
            string other = Path.Combine(root, "customdata", "Not selected");
            Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(other, "override_references.xml"), RuleCaptureXml(999));
            var packs = new List<ContentOverlayPack>
            {
                new("references", "References", overlayRoot, overlayData, overlayData,
                    1, true, overlayMode, "selected overlay")
            };
            var resolver = new FileSystemCharacterSourceDataResolver(new MutableContentOverlayCatalogService(
                Path.Combine(root, "data"), Path.Combine(root, "lang"), packs));
            var context = resolver.TryCreateContext(RuleCaptureCharacterXml(custom: true))!;
            Assert.IsTrue(context.TryCaptureRuleSources(out var capture));
            Assert.AreEqual("201", XDocument.Parse(capture.EffectiveReferencesXml).Descendants("page").Single().Value);
            CollectionAssert.AreEqual(new[] { "SG", "SR5" }, capture.EnabledSourcebooks.ToArray());
            AssertRuleCaptureDigests(capture);

            // Changing shadowed raw input still changes provenance, not the effective XML.
            File.WriteAllText(Path.Combine(root, "data", "references.xml"), RuleCaptureXml(160));
            var fresh = resolver.TryCreateContext(RuleCaptureCharacterXml(custom: true))!;
            Assert.IsTrue(fresh.TryCaptureRuleSources(out var changedBase));
            Assert.AreEqual(capture.EffectiveReferencesXml, changedBase.EffectiveReferencesXml);
            Assert.AreEqual(capture.EffectiveReferencesXmlDigest, changedBase.EffectiveReferencesXmlDigest);
            Assert.AreNotEqual(capture.EffectiveReferencesInputsDigest, changedBase.EffectiveReferencesInputsDigest);
            Assert.AreEqual(capture.SelectedReferencesCustomDataInputsDigest, changedBase.SelectedReferencesCustomDataInputsDigest);

            File.WriteAllText(selectedPath, RuleCaptureXml(202));
            fresh = resolver.TryCreateContext(RuleCaptureCharacterXml(custom: true))!;
            Assert.IsTrue(fresh.TryCaptureRuleSources(out var changedCustom));
            Assert.AreNotEqual(changedBase.SelectedReferencesCustomDataInputsDigest, changedCustom.SelectedReferencesCustomDataInputsDigest);
            Assert.AreEqual(changedBase.EffectiveReferencesInputsDigest, changedCustom.EffectiveReferencesInputsDigest);
            Assert.AreEqual("202", XDocument.Parse(changedCustom.EffectiveReferencesXml).Descendants("page").Single().Value);
        }
        finally { DeleteTempDirectory(overlayRoot); DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("empty")]
    [DataRow("duplicate-id")]
    [DataRow("duplicate-container")]
    [DataRow("duplicate-field")]
    [DataRow("duplicate-custom")]
    [DataRow("duplicate-overlay")]
    [DataRow("nested-field")]
    [DataRow("dtd")]
    [DataRow("oversized")]
    [DataRow("oversized-result")]
    [DataRow("missing-profile")]
    [DataRow("duplicate-profile")]
    public void Rule_source_capture_rejects_missing_ambiguous_and_unsafe_inputs(string failure)
    {
        // A selected directory forces the generic target-merging branch, which
        // would otherwise silently coalesce duplicate base/custom reference IDs.
        string root = CreateRuleCaptureFixture(custom: true);
        try
        {
            string path = Path.Combine(root, "data", "references.xml");
            XElement row = XElement.Parse(RuleCaptureXml()).Element("rules")!.Element("rule")!;
            var packs = new List<ContentOverlayPack>();
            switch (failure)
            {
                case "missing": File.Delete(path); break;
                case "empty": File.WriteAllText(path, "<chummer><rules/></chummer>"); break;
                case "duplicate-id": File.WriteAllText(path, new XElement("chummer", new XElement("rules", row, new XElement(row))).ToString()); break;
                case "duplicate-container": File.WriteAllText(path, new XElement("chummer", new XElement("rules", row), new XElement("rules")).ToString()); break;
                case "duplicate-field": row.Add(new XElement("page", "999")); File.WriteAllText(path, new XElement("chummer", new XElement("rules", row)).ToString()); break;
                case "duplicate-custom": File.WriteAllText(Path.Combine(root, "customdata", "Selected", "override_references.xml"),
                    new XElement("chummer", new XElement("rules", row, new XElement(row))).ToString()); break;
                case "duplicate-overlay":
                    string overlay = Path.Combine(root, "overlay");
                    Directory.CreateDirectory(overlay);
                    File.WriteAllText(Path.Combine(overlay, "references.fragment.xml"),
                        new XElement("chummer", new XElement("rules", row, new XElement(row))).ToString());
                    packs.Add(new ContentOverlayPack("duplicate", "Duplicate", overlay, overlay, overlay,
                        1, true, ContentOverlayModes.MergeCatalog, "duplicate raw input"));
                    break;
                case "nested-field": row.Element("page")!.ReplaceNodes(new XElement("nested", "159"));
                    File.WriteAllText(path, new XElement("chummer", new XElement("rules", row)).ToString()); break;
                case "dtd": File.WriteAllText(path, "<!DOCTYPE chummer [<!ENTITY local 'forged'>]>" + RuleCaptureXml().Replace("Initiative Score", "&local;", StringComparison.Ordinal)); break;
                case "oversized": File.WriteAllText(path, RuleCaptureXml().Replace("Initiative Score", new string('x', 4 * 1024 * 1024), StringComparison.Ordinal)); break;
                case "oversized-result":
                    string largeRow = RuleCaptureXml().Replace("Initiative Score", new string('x', 2 * 1024 * 1024), StringComparison.Ordinal);
                    File.WriteAllText(path, largeRow);
                    File.WriteAllText(Path.Combine(root, "customdata", "Selected", "custom_references.xml"),
                        largeRow.Replace("A5D18354-17D4-4102-9295-03E6D125CB67", "A5D18354-17D4-4102-9295-03E6D125CB68", StringComparison.Ordinal));
                    break;
                case "missing-profile": File.WriteAllText(Path.Combine(root, "data", "settings.xml"), "<chummer><settings/></chummer>"); break;
                case "duplicate-profile":
                    string settingsPath = Path.Combine(root, "data", "settings.xml");
                    XDocument settings = XDocument.Load(settingsPath);
                    settings.Root!.Element("settings")!.Add(new XElement(settings.Descendants("setting").Single()));
                    settings.Save(settingsPath);
                    break;
                default: Assert.Fail($"Unknown failure: {failure}"); break;
            }
            var context = new FileSystemCharacterSourceDataResolver(new MutableContentOverlayCatalogService(
                Path.Combine(root, "data"), Path.Combine(root, "lang"), packs))
                .TryCreateContext(RuleCaptureCharacterXml(custom: true));
            if (failure is "missing-profile" or "duplicate-profile")
                Assert.IsNull(context);
            else
            {
                Assert.IsNotNull(context);
                Assert.IsFalse(context.TryCaptureRuleSources(out var capture));
                Assert.AreSame(CharacterRuleSourceCapture.Unavailable, capture);
                Assert.AreEqual(string.Empty, capture.EffectiveReferencesXml);
            }
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Rule_source_capture_detaches_constructor_books_and_returned_xml_from_source_storage()
    {
        string root = CreateRuleCaptureFixture();
        try
        {
            var context = CreateContext(root, RuleCaptureCharacterXml())!;
            Assert.IsTrue(context.TryCaptureRuleSources(out var capture));
            string[] suppliedBooks = capture.EnabledSourcebooks.ToArray();
            var copied = new CharacterRuleSourceCapture(capture.RawCharacterXmlDigest, capture.SettingsProfileId, suppliedBooks,
                capture.RawProfileInputsDigest, capture.EffectiveReferencesInputsDigest,
                capture.SelectedReferencesCustomDataInputsDigest, capture.EffectiveReferencesXml,
                capture.EffectiveReferencesXmlDigest);
            suppliedBooks[0] = "FORGED";
            Assert.AreNotEqual("FORGED", copied.EnabledSourcebooks[0]);
            Assert.ThrowsExactly<NotSupportedException>(() => ((IList<string>)capture.EnabledSourcebooks)[0] = "FORGED");
            byte[] callerBytes = System.Text.Encoding.UTF8.GetBytes(capture.EffectiveReferencesXml);
            Array.Fill(callerBytes, (byte)'x');
            Assert.IsTrue(context.TryCaptureRuleSources(out var next));
            Assert.AreNotSame(capture, next);
            Assert.AreNotSame(capture.EnabledSourcebooks, next.EnabledSourcebooks);
            Assert.AreEqual(capture.EffectiveReferencesXml, next.EffectiveReferencesXml);
            AssertRuleCaptureDigests(next);
            File.WriteAllText(Path.Combine(root, "data", "references.xml"), RuleCaptureXml(999));
            Assert.AreEqual("159", XDocument.Parse(capture.EffectiveReferencesXml).Descendants("page").Single().Value);
            Assert.IsFalse(context.TryCaptureRuleSources(out _));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("references")]
    [DataRow("settings")]
    [DataRow("custom")]
    [DataRow("catalog")]
    public void Rule_source_capture_drift_is_sticky_but_a_fresh_context_can_recover(string changedInput)
    {
        string root = CreateRuleCaptureFixture(custom: true);
        try
        {
            string customPath = Path.Combine(root, "customdata", "Selected", "override_references.xml");
            File.WriteAllText(customPath, RuleCaptureXml(160));
            var packs = new List<ContentOverlayPack>();
            var resolver = new FileSystemCharacterSourceDataResolver(new MutableContentOverlayCatalogService(
                Path.Combine(root, "data"), Path.Combine(root, "lang"), packs));
            string xml = RuleCaptureCharacterXml(custom: true);
            var context = resolver.TryCreateContext(xml)!;
            Assert.IsTrue(context.TryCaptureRuleSources(out var initial));
            string path = changedInput switch
            {
                "settings" => Path.Combine(root, "data", "settings.xml"),
                "custom" => customPath,
                _ => Path.Combine(root, "data", "references.xml")
            };
            byte[] original = File.ReadAllBytes(path);
            if (changedInput == "catalog")
                packs.Add(new ContentOverlayPack("disabled", "Disabled", root, Path.Combine(root, "data"), root,
                    1, false, ContentOverlayModes.ReplaceFile, "new catalog membership"));
            else
                File.AppendAllText(path, "\n<!-- changed captured input -->");
            Assert.IsFalse(context.TryCaptureRuleSources(out var rejected));
            Assert.AreSame(CharacterRuleSourceCapture.Unavailable, rejected);
            if (changedInput == "catalog") packs.Clear(); else File.WriteAllBytes(path, original);
            Assert.IsFalse(context.TryCaptureRuleSources(out _), "Restore must not revive a drifted snapshot.");
            var fresh = resolver.TryCreateContext(xml)!;
            Assert.IsTrue(fresh.TryCaptureRuleSources(out var recovered));
            Assert.AreEqual(initial.EffectiveReferencesXml, recovered.EffectiveReferencesXml);
            Assert.AreEqual(initial.EffectiveReferencesInputsDigest, recovered.EffectiveReferencesInputsDigest);
            Assert.AreEqual(initial.SelectedReferencesCustomDataInputsDigest, recovered.SelectedReferencesCustomDataInputsDigest);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("rewrite")]
    [DataRow("delete")]
    public void Rule_source_capture_rejects_newly_observed_reference_drift_before_publication(string mutation)
    {
        string root = CreateRuleCaptureFixture();
        try
        {
            string path = Path.GetFullPath(Path.Combine(root, "data", "references.xml"));
            int mutations = 0;
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), observed =>
                {
                    if (observed == path && mutations++ == 0)
                    {
                        if (mutation == "delete") File.Delete(path);
                        else File.WriteAllText(path, RuleCaptureXml(999));
                    }
                });
            var context = resolver.TryCreateContext(RuleCaptureCharacterXml())!;
            Assert.IsFalse(context.TryCaptureRuleSources(out var rejected));
            Assert.AreSame(CharacterRuleSourceCapture.Unavailable, rejected);
            Assert.AreEqual(1, mutations);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
            Assert.IsFalse(context.TryCaptureRuleSources(out var repeated));
            Assert.AreSame(CharacterRuleSourceCapture.Unavailable, repeated);
            Assert.AreEqual(1, mutations, "A poisoned context must not reread and admit the changed file.");
            File.WriteAllText(path, RuleCaptureXml(999));
            Assert.IsFalse(context.TryCaptureRuleSources(out _), "Restoring bytes must not revive the old context.");
            Assert.AreEqual(1, mutations);
            var fresh = resolver.TryCreateContext(RuleCaptureCharacterXml())!;
            Assert.IsTrue(fresh.TryCaptureRuleSources(out var recovered));
            Assert.AreEqual("999", XDocument.Parse(recovered.EffectiveReferencesXml).Descendants("page").Single().Value);
            AssertRuleCaptureDigests(recovered);
            Assert.AreEqual(2, mutations, "Only the fresh context may capture the now-stable source.");
            Assert.IsFalse(context.TryCaptureRuleSources(out _), "Fresh admission must not revive the old context.");
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("base")]
    [DataRow("overlay")]
    [DataRow("custom")]
    public void Rule_source_capture_bounds_reference_reads_before_callback_and_xml_parse(string inputKind)
    {
        string root = CreateRuleCaptureFixture(custom: true);
        try
        {
            string path = inputKind == "custom"
                ? Path.Combine(root, "customdata", "Selected", "override_references.xml")
                : Path.Combine(root, inputKind == "overlay" ? "overlay" : "data", "references.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, RuleCaptureXml().Replace("Initiative Score", new string('x', 4 * 1024 * 1024), StringComparison.Ordinal));
            var packs = new List<ContentOverlayPack>();
            if (inputKind == "overlay")
                packs.Add(new ContentOverlayPack("large", "Large", root, Path.GetDirectoryName(path)!, root,
                    1, true, ContentOverlayModes.ReplaceFile, "bounded overlay"));
            int callbacksForOversizedInput = 0;
            var resolver = new FileSystemCharacterSourceDataResolver(new MutableContentOverlayCatalogService(
                Path.Combine(root, "data"), Path.Combine(root, "lang"), packs), observed =>
                {
                    if (observed == Path.GetFullPath(path)) callbacksForOversizedInput++;
                });
            var context = resolver.TryCreateContext(RuleCaptureCharacterXml(custom: true))!;
            Assert.IsNotNull(context);
            Assert.IsFalse(context.TryCaptureRuleSources(out var capture));
            Assert.AreSame(CharacterRuleSourceCapture.Unavailable, capture);
            Assert.AreEqual(0, callbacksForOversizedInput);
            Assert.IsFalse(resolver.LastSourceInputSnapshotDiagnostics!.PhysicalXmlParsesByPath.ContainsKey(Path.GetFullPath(path)));
            Assert.IsFalse(resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadsByPath.ContainsKey(Path.GetFullPath(path)));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("id")]
    [DataRow("name")]
    public void Rule_source_capture_supports_exact_partial_legacy_amendments(string identifierKind)
    {
        string root = CreateRuleCaptureFixture(custom: true);
        try
        {
            string identifier = identifierKind == "id"
                ? "<id>A5D18354-17D4-4102-9295-03E6D125CB67</id>" : "<name>Initiative Score</name>";
            File.WriteAllText(Path.Combine(root, "customdata", "Selected", "amend_references.xml"),
                $"<chummer><rules><rule>{identifier}<page>177</page></rule></rules></chummer>");
            var context = CreateContext(root, RuleCaptureCharacterXml(custom: true))!;
            Assert.IsTrue(context.TryCaptureRuleSources(out var capture));
            XElement row = XDocument.Parse(capture.EffectiveReferencesXml).Descendants("rule").Single();
            Assert.AreEqual("A5D18354-17D4-4102-9295-03E6D125CB67", row.Element("id")!.Value);
            Assert.AreEqual("SR5", row.Element("source")!.Value);
            Assert.AreEqual("Initiative Score", row.Element("name")!.Value);
            Assert.AreEqual("177", row.Element("page")!.Value);
            AssertRuleCaptureDigests(capture);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Rule_source_capture_binds_exact_character_xml_independently_of_same_profile_sources()
    {
        string root = CreateRuleCaptureFixture();
        try
        {
            string firstXml = CharacterXml("<alias>First</alias>");
            string secondXml = CharacterXml("<alias>Second</alias>");
            Assert.IsTrue(CreateContext(root, firstXml)!.TryCaptureRuleSources(out var first));
            Assert.IsTrue(CreateContext(root, secondXml)!.TryCaptureRuleSources(out var second));
            Assert.AreEqual("sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(firstXml))).ToLowerInvariant(), first.RawCharacterXmlDigest);
            Assert.AreEqual("sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(secondXml))).ToLowerInvariant(), second.RawCharacterXmlDigest);
            Assert.AreNotEqual(first.RawCharacterXmlDigest, second.RawCharacterXmlDigest);
            Assert.AreEqual(first.SettingsProfileId, second.SettingsProfileId);
            CollectionAssert.AreEqual(first.EnabledSourcebooks.ToArray(), second.EnabledSourcebooks.ToArray());
            Assert.AreEqual(first.RawProfileInputsDigest, second.RawProfileInputsDigest);
            Assert.AreEqual(first.EffectiveReferencesInputsDigest, second.EffectiveReferencesInputsDigest);
            Assert.AreEqual(first.SelectedReferencesCustomDataInputsDigest, second.SelectedReferencesCustomDataInputsDigest);
            Assert.AreEqual(first.EffectiveReferencesXml, second.EffectiveReferencesXml);
            Assert.AreEqual(first.EffectiveReferencesXmlDigest, second.EffectiveReferencesXmlDigest);
        }
        finally { DeleteTempDirectory(root); }
    }

    private static string RuleCaptureXml(int page = 159) =>
        $"<chummer><rules><rule><id>A5D18354-17D4-4102-9295-03E6D125CB67</id><name>Initiative Score</name><source>SR5</source><page>{page}</page></rule></rules></chummer>";

    private static string RuleCaptureCharacterXml(bool custom = false) => CharacterXml(custom
        ? "<customdatadirectorynames><directoryname>Selected</directoryname></customdatadirectorynames>" : "");

    private static string CreateRuleCaptureFixture(bool custom = false)
    {
        string root = CreateTempDirectory();
        WriteBaseContent(root, custom
            ? "<customdatadirectoryname><directoryname>Selected</directoryname><order>0</order><enabled>True</enabled></customdatadirectoryname>" : "");
        if (custom) Directory.CreateDirectory(Path.Combine(root, "customdata", "Selected"));
        File.WriteAllText(Path.Combine(root, "data", "references.xml"), RuleCaptureXml());
        return root;
    }

    private static void AssertRuleCaptureDigests(CharacterRuleSourceCapture capture)
    {
        byte[] actualBytes = System.Text.Encoding.UTF8.GetBytes(capture.EffectiveReferencesXml);
        Assert.IsLessThanOrEqualTo(4 * 1024 * 1024, actualBytes.Length);
        string expected = "sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(actualBytes)).ToLowerInvariant();
        Assert.AreEqual(expected, capture.EffectiveReferencesXmlDigest);
        foreach (string digest in new[] { capture.RawCharacterXmlDigest, capture.RawProfileInputsDigest, capture.EffectiveReferencesInputsDigest,
                     capture.SelectedReferencesCustomDataInputsDigest, capture.EffectiveReferencesXmlDigest })
            Assert.IsTrue(CharacterCreationPrerequisiteAuthorityDigest.IsCanonical(digest));
    }


    [TestMethod]
    public void Setting_observation_reads_real_Standard_leaves_without_inventing_consumption()
    {
        var document = XDocument.Load(Path.Combine(FindCoreRoot(), "Chummer", "data", "settings.xml"));
        var standard = document.Descendants("setting").Single(row => row.Element("name")?.Value == "Standard");
        string digest = CharacterCreationFinalizationDigest.Compute(standard.ToString(SaveOptions.DisableFormatting));
        Assert.IsTrue(CharacterCreationSettingsObservation.TryCapture(standard.ToString(SaveOptions.DisableFormatting), digest, out var observation));
        foreach (var key in new[] { CharacterCreationObservedSetting.AttributeKarma, CharacterCreationObservedSetting.SecondMaximumAttribute,
                     CharacterCreationObservedSetting.KnowledgePoints, CharacterCreationObservedSetting.ContactPoints,
                     CharacterCreationObservedSetting.ResourceExpression, CharacterCreationObservedSetting.NewActiveSkill })
            Assert.AreEqual(CharacterCreationSettingObservationState.Present, observation!.Settings.Single(row => row.Key == key).State);
        Assert.IsTrue(observation!.Settings.Count(row => row.State == CharacterCreationSettingObservationState.Opaque) > 50);
        Assert.IsFalse(System.Text.Json.JsonSerializer.Serialize(observation).Contains("<setting", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Live_setting_observation_distinguishes_duplicates_invalid_values_absence_and_source_drift()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty, "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>");
            WriteSkillsAuthorityFixture(root);
            string path = Path.Combine(root, "data", "settings.xml");
            var document = XDocument.Load(path);
            var settings = document.Descendants("setting").Single();
            settings.Elements("contactpointsexpression").Remove();
            settings.Elements("allowfreegrids").Remove();
            settings.Elements("qualitykarmalimit").Remove();
            settings.Add(new XElement("contactpointsexpression", "{CHAUnaug} * 3"),
                new XElement("contactpointsexpression", "{CHAUnaug} * 4"),
                new XElement("qualitykarmalimit", "unrecognized-private-value"),
                new XElement("private-key", "private-text /private/path"));
            document.Save(path);
            var context = CreateContext(root, CharacterXml())!;
            var source = (ICharacterCreationPolicyConsumptionSource)context;
            Assert.IsTrue(source.TryResolveCreationPolicyConsumption(out var policy));
            var observations = policy!.SettingObservations!.Settings;
            Assert.AreEqual(2, observations.Count(row => row.Key == CharacterCreationObservedSetting.ContactPoints));
            Assert.IsTrue(observations.Where(row => row.Key == CharacterCreationObservedSetting.ContactPoints)
                .All(row => row.State == CharacterCreationSettingObservationState.Duplicate && row.ValueDigest is null));
            Assert.AreEqual(CharacterCreationSettingObservationState.Invalid,
                observations.Single(row => row.Key == CharacterCreationObservedSetting.QualityLimit).State);
            Assert.AreEqual(CharacterCreationSettingObservationState.Absent,
                observations.Single(row => row.Key == CharacterCreationObservedSetting.FreeGrids).State);
            string json = System.Text.Json.JsonSerializer.Serialize(policy);
            Assert.IsFalse(json.Contains("private-", StringComparison.Ordinal));
            Assert.IsFalse(json.Contains("/private/path", StringComparison.Ordinal));
            Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var historical));
            Assert.IsNull(historical!.SettingObservations);
            Assert.AreNotEqual(historical.PolicyDigest, policy.PolicyDigest);
            settings.Element("contactpointsexpression")!.Value = "{CHAUnaug} * 5";
            document.Save(path);
            Assert.IsFalse(source.TryResolveCreationPolicyConsumption(out _));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Creation_lifestyle_quality_source_accepts_actual_literal_but_not_unsupported_cost_shapes()
    {
        XDocument catalog = XDocument.Load(Path.Combine(FindCoreRoot(), "Chummer", "data", "qualities.xml"));
        XElement source = catalog.Root!.Element("qualities")!.Elements("quality")
            .Single(row => row.Element("id")?.Value == "dca0897f-532a-43ab-8796-4ef761e829af");
        Assert.AreEqual("10", source.Element("bonus")!.Element("lifestylecost")!.Value);
        Assert.IsTrue(CharacterCreationLegacySourceProjector.IsQualitySourceProjectable(
            source.ToString(SaveOptions.DisableFormatting)));

        foreach (string effects in new[]
                 {
                     "<basiclifestylecost>10</basiclifestylecost>",
                     "<lifestylecost>10</lifestylecost><basiclifestylecost>-5</basiclifestylecost>"
                 })
        {
            var changed = new XElement(source);
            changed.Element("bonus")!.ReplaceWith(XElement.Parse("<bonus>" + effects + "</bonus>"));
            Assert.IsTrue(CharacterCreationLegacySourceProjector.IsQualitySourceProjectable(
                changed.ToString(SaveOptions.DisableFormatting)), effects);
        }

        string[] unsupported =
        [
            "<lifestylecost>-100.0001</lifestylecost>",
            "<lifestylecost>-101</lifestylecost>",
            "<lifestylecost>-100.00000000000000000000000000001</lifestylecost>",
            "<lifestylecost>Rating * 10</lifestylecost>",
            "<lifestylecost>1e2</lifestylecost>",
            "<lifestylecost>79228162514264337593543950336</lifestylecost>",
            "<lifestylecost condition=\"create\">10</lifestylecost>",
            "<lifestylecost><name>High</name><val>10</val></lifestylecost>",
            "<lifestylecost>10</lifestylecost><lifestylecost>20</lifestylecost>",
            "<basiclifestylecost>-100.0001</basiclifestylecost>",
            "<basiclifestylecost>Rating * 10</basiclifestylecost>",
            "<basiclifestylecost condition=\"create\">10</basiclifestylecost>",
            "<basiclifestylecost><name>High</name><val>10</val></basiclifestylecost>",
            "<basiclifestylecost>10</basiclifestylecost><basiclifestylecost>20</basiclifestylecost>",
            "<lifestylecost>10</lifestylecost><unknown-effect/>"
        ];
        foreach (string effects in unsupported)
        {
            var changed = new XElement(source);
            changed.Element("bonus")!.ReplaceWith(XElement.Parse("<bonus>" + effects + "</bonus>"));
            Assert.IsFalse(CharacterCreationLegacySourceProjector.IsQualitySourceProjectable(
                changed.ToString(SaveOptions.DisableFormatting)), effects);
        }
    }

    [TestMethod]
    [DataRow("f767c6fa-c316-428b-b15d-f7f96be97fba", "-10", true)]
    [DataRow("b3fce27e-d762-4eaa-9cb6-c62cfb2fbccf", "-20", true)]
    [DataRow("5ce51789-1ed2-446a-8aff-5f7f70969507", "-10", false)]
    public void Actual_negative_lifestyle_sources_keep_prerequisite_and_sibling_checks(
        string sourceId, string literal, bool unsupportedSibling)
    {
        XDocument catalog = XDocument.Load(Path.Combine(FindCoreRoot(), "Chummer", "data", "qualities.xml"));
        XElement source = catalog.Root!.Element("qualities")!.Elements("quality")
            .Single(row => row.Element("id")?.Value == sourceId);
        Assert.AreEqual(literal, source.Element("bonus")!.Element("lifestylecost")!.Value);
        Assert.IsNotNull(source.Element("required"));
        Assert.IsFalse(CharacterCreationLegacySourceProjector.IsQualitySourceProjectable(
            source.ToString(SaveOptions.DisableFormatting)), "The real source still requires unadmitted prerequisites.");

        // These are explicit fixture variants, not admission of the original quality.
        var unconditional = new XElement(source);
        unconditional.Elements("required").Remove();
        unconditional.Elements("forbidden").Remove();
        Assert.AreEqual(!unsupportedSibling, CharacterCreationLegacySourceProjector.IsQualitySourceProjectable(
            unconditional.ToString(SaveOptions.DisableFormatting)));
        unconditional.Element("bonus")!.Elements().Where(effect => effect.Name != "lifestylecost").Remove();
        unconditional.SetElementValue("name", "Unconditional discount fixture");
        Assert.IsTrue(CharacterCreationLegacySourceProjector.IsQualitySourceProjectable(
            unconditional.ToString(SaveOptions.DisableFormatting)), "Literal admission must not depend on a quality name.");

        foreach (string unsupported in new[]
        {
            "<lifestylecost condition=\"once\">-10</lifestylecost>",
            "<lifestylecost name=\"Low\">-10</lifestylecost>",
            "<lifestylecost><name>Low</name><val>-10</val></lifestylecost>",
            "<lifestylecost>-10 * Rating</lifestylecost>",
            "<lifestylecost>-10</lifestylecost><unknown-effect/>"
        })
        {
            var changed = new XElement(unconditional);
            changed.Element("bonus")!.ReplaceWith(XElement.Parse("<bonus>" + unsupported + "</bonus>"));
            Assert.IsFalse(CharacterCreationLegacySourceProjector.IsQualitySourceProjectable(
                changed.ToString(SaveOptions.DisableFormatting)), unsupported);
        }
    }

    [TestMethod]
    public void Creation_lifestyle_quality_requires_enabled_source_and_rejects_source_drift()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteQualityCostPolicyFixture(root, string.Empty, string.Empty);
            XDocument catalog = XDocument.Load(Path.Combine(FindCoreRoot(), "Chummer", "data", "qualities.xml"));
            XElement source = catalog.Root!.Element("qualities")!.Elements("quality")
                .Single(row => row.Element("id")?.Value == "dca0897f-532a-43ab-8796-4ef761e829af");
            string qualityPath = Path.Combine(root, "data", "qualities.xml");
            new XDocument(new XElement("chummer", new XElement("qualities", new XElement(source)))).Save(qualityPath);
            Assert.IsTrue(CreateContext(root, CharacterXml())!.TryResolveCreationQualitiesAuthority(out var disabled));
            Assert.IsFalse(disabled.Options.Single().IsSelectable);
            Assert.AreEqual("creation-qualities-source-disabled", disabled.Options.Single().DisableReasonKey);

            string settingsPath = Path.Combine(root, "data", "settings.xml");
            File.WriteAllText(settingsPath, File.ReadAllText(settingsPath).Replace(
                "</books>", "<book>RF</book></books>", StringComparison.Ordinal));
            var context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationQualitiesAuthority(out var admitted));
            Assert.IsTrue(admitted.IsAuthoritative, string.Join(",", admitted.Blockers));
            Assert.IsTrue(admitted.Options.Single().IsSelectable);

            var changed = new XElement(source);
            changed.Element("bonus")!.SetElementValue("lifestylecost", "20");
            new XDocument(new XElement("chummer", new XElement("qualities", changed))).Save(qualityPath);
            Assert.IsTrue(context.TryResolveCreationQualitiesAuthority(out var stale));
            Assert.IsFalse(stale.IsAuthoritative,
                "A diagnostic projection must not authorize changed quality source bytes.");
            CollectionAssert.Contains(stale.Blockers.ToArray(), CharacterCreationQualitiesBlockers.AuthorityUnavailable);
            Assert.IsTrue(CreateContext(root, CharacterXml())!.TryResolveCreationQualitiesAuthority(out var refreshed));
            Assert.IsTrue(refreshed.Options.Single().IsSelectable);
            Assert.AreNotEqual(admitted.AuthorityDigest, refreshed.AuthorityDigest);
            Assert.AreNotEqual(admitted.Options.Single().SourceNodeDigest, refreshed.Options.Single().SourceNodeDigest);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Selected_settings_feed_the_same_books_and_values_to_profile_and_canonical_consumers_once()
    {
        string root = CreateTempDirectory();
        try
        {
            string path = WriteSelectedSettingsFixture(root,
                "<books amendoperation=\"REPLACE\"><book>SR5</book></books>"
                + "<buildpoints amendoperation=\"APPEND\">0</buildpoints>"
                + "<maxskillratingcreate>4</maxskillratingcreate><karmacost><karmaattribute>7</karmaattribute></karmacost>"
                + "<private-mechanic>private-value</private-mechanic>");
            var skillsDocument = XDocument.Load(Path.Combine(root, "data", "skills.xml"));
            // Keep both enabled Athletics members: the disabled book is exercised by an
            // independent ungrouped skill, so authoritative group validation remains meaningful.
            var disabledSkill = new XElement(skillsDocument.Root!.Element("skills")!.Elements("skill").First());
            disabledSkill.SetElementValue("id", "30000000-0000-0000-0000-000000000003");
            disabledSkill.SetElementValue("name", "Disabled Book Skill");
            disabledSkill.SetElementValue("skillgroup", string.Empty);
            disabledSkill.SetElementValue("source", "SG");
            skillsDocument.Root.Element("skills")!.Add(disabledSkill);
            skillsDocument.Save(Path.Combine(root, "data", "skills.xml"));
            var context = CreateContext(root, SelectedSettingsCharacterXml())!;
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationSourceProfile(out var profile));
            Assert.AreEqual((int?)250, profile.BuildPoints); // APPEND runs once, including later target reads.
            CollectionAssert.AreEqual(new[] { "SR5" }, profile.EnabledSourcebooks.ToArray());
            Assert.IsTrue(context.TryIsBookEnabled("SG", out bool enabled));
            Assert.IsFalse(enabled);
            Assert.IsFalse(context.TryResolveActiveSkillSource("30000000-0000-0000-0000-000000000003", out _));
            Assert.IsTrue(context.TryResolveActiveSkillSource("30000000-0000-0000-0000-000000000001", out _));
            Assert.IsTrue(context.TryResolveActiveSkillSource("30000000-0000-0000-0000-000000000002", out _));
            Assert.IsTrue(context.TryResolveCreationAttributePolicy(out var attributes));
            Assert.AreEqual(7, attributes!.KarmaAttribute);
            Assert.AreEqual(profile.RawProfileInputsDigest, attributes.RawProfileInputsDigest);
            Assert.IsTrue(context.TryResolveCreationSkillsAuthority(out var skills));
            Assert.IsTrue(skills.IsAuthoritative, string.Join(",", skills.Blockers));
            Assert.AreEqual(4, skills.MaxActiveSkillRatingCreate);
            Assert.AreEqual(profile.RawProfileInputsDigest, skills.RawProfileInputsDigest);
            Assert.IsTrue(context.TryResolveCareerSettingsProfile(out string xml, out _));
            var effective = XElement.Parse(xml);
            Assert.AreEqual("250", effective.Element("buildpoints")!.Value);
            Assert.AreEqual("private-value", effective.Element("private-mechanic")!.Value);
            Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var policy));
            CollectionAssert.AreEqual(profile.EnabledSourcebooks.ToArray(), policy!.EnabledSourcebooks.ToArray());
            Assert.AreEqual(profile.RawProfileInputsDigest, policy.ProfileInputsDigest);
            Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(effective.Element("books")!.ToString(SaveOptions.DisableFormatting)),
                policy.BooksInputsDigest);
            Assert.AreEqual(CharacterCreationPolicyDisposition.Unsupported,
                policy.Domains.Single(row => row.Domain == CharacterCreationPolicyDomain.Amendments).Disposition);
            Assert.AreEqual(CharacterCreationPolicyDisposition.Missing,
                policy.Domains.Single(row => row.Domain == CharacterCreationPolicyDomain.CharacterMechanics).Disposition);
            string json = System.Text.Json.JsonSerializer.Serialize(policy);
            Assert.IsFalse(json.Contains("private-", StringComparison.Ordinal));
            Assert.IsFalse(json.Contains(path, StringComparison.Ordinal));
            Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var repeated));
            Assert.AreEqual(json, System.Text.Json.JsonSerializer.Serialize(repeated));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Effective_policy_legacy_identity_reuse_preserves_canonical_output_and_context_isolation()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteLegacyPolicyIdentityFixture(root, "<private-parent><private-leaf>private-value</private-leaf>"
                + "<private-leaf xmlns=\"urn:private-namespace\">private-path</private-leaf></private-parent>");
            var context = CreateContext(root, CharacterXml())!;
            var cache = LegacySettingIdentityCache(context);
            Assert.HasCount(0, cache);
            Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var first));
            AssertLegacySettingIdentities(context, first!);
            var entries = cache.ToArray();
            Assert.IsTrue(entries.Length > 0);
            Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var repeated));
            foreach (var entry in entries)
                Assert.AreSame(entry.Value.Digest, cache[entry.Key].Digest,
                    "Unchanged identity must reuse its digest without a timing threshold.");
            string json = System.Text.Json.JsonSerializer.Serialize(first);
            Assert.AreEqual(json, System.Text.Json.JsonSerializer.Serialize(repeated));
            Assert.IsFalse(json.Contains("private-", StringComparison.Ordinal));

            var cold = CreateContext(root, CharacterXml())!;
            Assert.AreNotSame(cache, LegacySettingIdentityCache(cold));
            Assert.HasCount(0, LegacySettingIdentityCache(cold));
            Assert.IsTrue(cold.TryResolveCreationEffectivePolicy(out var current));
            Assert.AreEqual(json, System.Text.Json.JsonSerializer.Serialize(current));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("name")]
    [DataRow("parent")]
    [DataRow("order")]
    public void Effective_policy_legacy_identity_reuse_rechecks_each_preimage_before_a_hit(string change)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteLegacyPolicyIdentityFixture(root, "<private-parent><private-leaf>private-value</private-leaf></private-parent>");
            var context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var before));
            var cache = LegacySettingIdentityCache(context);
            var slot = cache.Single(entry => entry.Value.Name == "private-leaf");
            var compute = context.GetType().GetMethod("LegacySettingIdentity",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            string name = new string(slot.Value.Name.ToCharArray());
            string? parent = new string(slot.Value.Parent!.ToCharArray());
            Assert.AreSame(slot.Value.Digest, compute.Invoke(context, [slot.Key, name, parent]));
            int order = change == "order" ? slot.Key + 1 : slot.Key;
            if (change == "name") name = "private-other-leaf";
            if (change == "parent") parent = "private-other-parent";
            // Real source drift is rejected before reuse. Seed a different previous
            // preimage here to exercise the comparison inside the real resolver too.
            string changed = (string)compute.Invoke(context, [order, name, parent])!;
            Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(new
                { Order = order, Name = name, Parent = parent }), changed);
            Assert.AreNotEqual(slot.Value.Digest, changed);
            Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var repeated));
            Assert.AreEqual(before!.PolicyDigest, repeated!.PolicyDigest);
            Assert.AreEqual(slot.Value.Digest, cache[slot.Key].Digest);
            AssertLegacySettingIdentities(context, repeated);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("name")]
    [DataRow("parent")]
    [DataRow("order")]
    [DataRow("namespace")]
    [DataRow("value")]
    [DataRow("authority")]
    public void Effective_policy_legacy_identity_changes_require_cold_current_authority(string change)
    {
        string root = CreateTempDirectory();
        try
        {
            string path = WriteLegacyPolicyIdentityFixture(root, "<maxskillratingcreate>4</maxskillratingcreate>"
                + "<private-parent><private-first>one</private-first><private-second>two</private-second></private-parent>");
            // Policy sources include the exact XML bytes, including any encoding preamble.
            byte[] original = File.ReadAllBytes(path);
            var context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var before));
            Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var warm));
            Assert.AreEqual(before!.PolicyDigest, warm!.PolicyDigest);
            var document = XDocument.Load(path);
            var parent = document.Descendants("private-parent").Single();
            var first = parent.Element("private-first")!;
            switch (change)
            {
                case "name": first.Name = "private-renamed"; break;
                case "parent": parent.Name = "private-renamed-parent"; break;
                case "order": first.Remove(); parent.Add(first); break;
                case "namespace": first.Name = XName.Get("private-first", "urn:private-changed"); break;
                case "value": first.Value = "private-new-value"; break;
                case "authority": document.Descendants("maxskillratingcreate").Single().Value = "5"; break;
            }
            document.Save(path);
            Assert.IsFalse(context.TryResolveCreationEffectivePolicy(out _));
            var cold = CreateContext(root, CharacterXml())!;
            Assert.HasCount(0, LegacySettingIdentityCache(cold));
            Assert.IsTrue(cold.TryResolveCreationEffectivePolicy(out var current));
            AssertLegacySettingIdentities(cold, current!);
            Assert.AreNotEqual(before.PolicyDigest, current!.PolicyDigest);
            string[] oldIds = before.Settings.Skip(3).Select(row => row.SettingId).ToArray();
            string[] newIds = current.Settings.Skip(3).Select(row => row.SettingId).ToArray();
            if (change is "value" or "authority") CollectionAssert.AreEqual(oldIds, newIds);
            else Assert.IsFalse(oldIds.SequenceEqual(newIds));
            Assert.IsTrue(cold.TryResolveCreationSkillsAuthority(out var skills));
            Assert.IsTrue(skills.IsAuthoritative, string.Join(",", skills.Blockers));
            Assert.AreEqual(change == "authority" ? 5 : 4, skills.MaxActiveSkillRatingCreate);
            Assert.AreEqual((int?)skills.MaxActiveSkillRatingCreate,
                current.Settings.Single(row => row.SettingId == CharacterCreationEffectivePolicyContext.ActiveLimit).IntegerValue);
            File.WriteAllBytes(path, original);
            Assert.IsFalse(context.TryResolveCreationEffectivePolicy(out _));
            Assert.IsFalse(cold.TryResolveCreationEffectivePolicy(out _));
            Assert.IsTrue(CreateContext(root, CharacterXml())!.TryResolveCreationEffectivePolicy(out var restored));
            Assert.AreEqual(before.PolicyDigest, restored!.PolicyDigest);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(256)]
    [DataRow(257)]
    public void Effective_policy_legacy_identity_reuse_bounds_names_and_orders_without_changing_digest(int length)
    {
        string root = CreateTempDirectory();
        try
        {
            string name = "n" + new string('x', length - 1);
            string parent = "p" + new string('x', length - 1);
            WriteLegacyPolicyIdentityFixture(root, $"<{name}>private-value</{name}><{parent}><leaf>private-value</leaf></{parent}>");
            var context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var first));
            AssertLegacySettingIdentities(context, first!);
            var cache = LegacySettingIdentityCache(context);
            Assert.AreEqual(length == 256, cache.Values.Any(entry => entry.Name == name));
            Assert.AreEqual(length == 256, cache.Values.Any(entry => entry.Parent == parent));
            Assert.IsTrue(cache.Keys.All(order => order >= 0 && order < CharacterCreationEffectivePolicyContext.MaximumSettings));
            Assert.IsTrue(cache.Values.All(entry => entry.Name.Length <= 256 && (entry.Parent?.Length ?? 0) <= 256));
            int retained = cache.Count;
            var compute = context.GetType().GetMethod("LegacySettingIdentity",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            foreach (int order in new[] { -1, CharacterCreationEffectivePolicyContext.MaximumSettings })
            {
                Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(new
                    { Order = order, Name = "leaf", Parent = "setting" }),
                    compute.Invoke(context, [order, "leaf", "setting"]));
                Assert.IsFalse(cache.ContainsKey(order));
                Assert.HasCount(retained, cache);
            }
            Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var repeated));
            Assert.AreEqual(first!.PolicyDigest, repeated!.PolicyDigest);
        }
        finally { DeleteTempDirectory(root); }
    }

    private static string WriteLegacyPolicyIdentityFixture(string root, string fields)
    {
        WriteBaseContent(root, string.Empty, "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
            + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable><sumtoten>10</sumtoten>");
        WritePriorityFixture(root);
        WriteSkillsAuthorityFixture(root);
        string path = Path.Combine(root, "data", "settings.xml");
        var document = XDocument.Load(path);
        document.Descendants("setting").Single().Add(XElement.Parse("<fields>" + fields + "</fields>").Elements());
        document.Save(path);
        return path;
    }

    private static Dictionary<int, (string Name, string? Parent, string Digest)> LegacySettingIdentityCache(
        ICharacterSourceDataContext context)
        => (Dictionary<int, (string Name, string? Parent, string Digest)>)context.GetType()
            .GetField("_legacySettingIdentities", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(context)!;

    private static void AssertLegacySettingIdentities(ICharacterSourceDataContext context, CharacterCreationEffectivePolicyContext policy)
    {
        Assert.IsTrue(context.TryResolveCareerSettingsProfile(out string xml, out _));
        string[] represented = ["id", "name", "buildmethod", "books", "customdatadirectorynames",
            "maxskillratingcreate", "maxskillrating", "maxknowledgeskillratingcreate", "maxknowledgeskillrating"];
        // Career export renames the selected <setting> row to <settings>.
        // Restore only the wrapper so top-level leaves have their catalog parent.
        var catalogRow = XElement.Parse(xml);
        Assert.AreEqual(XName.Get("settings"), catalogRow.Name);
        catalogRow.Name = "setting";
        string[] expected = catalogRow.Elements()
            .Where(node => node.Name.NamespaceName.Length != 0 || !represented.Contains(node.Name.LocalName, StringComparer.Ordinal))
            .SelectMany(node => node.DescendantsAndSelf().Where(child => !child.HasElements))
            .Select((node, order) => "legacy:" + CharacterCreationFinalizationDigest.Compute(new
                { Order = order, Name = node.Name.ToString(), Parent = node.Parent?.Name.ToString() })).ToArray();
        CollectionAssert.AreEqual(expected, policy.Settings.Skip(3).Select(row => row.SettingId).ToArray());
        Assert.AreEqual(CharacterCreationEffectivePolicyContext.ComputeDigest(policy), policy.PolicyDigest);
    }

    [TestMethod]
    public void Selected_settings_reject_the_two_row_repeated_identifier_A_B_A_repro()
    {
        string root = CreateTempDirectory();
        try
        {
            string path = WriteSelectedSettingsFixture(root, string.Empty);
            const string otherId = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb";
            // Row one matches A, then writes A followed by B. Row two matches B,
            // writes B followed by A, and changes a value before the final identity check.
            File.WriteAllText(path, $"""
                <chummer><settings>
                  <setting><id>{SettingsId}</id><id>{otherId}</id></setting>
                  <setting><id>{otherId}</id><id>{SettingsId}</id><maxskillratingcreate>4</maxskillratingcreate></setting>
                </settings></chummer>
                """);
            Assert.IsNull(CreateContext(root, SelectedSettingsCharacterXml()));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("same-id")]
    [DataRow("name")]
    [DataRow("isidnode")]
    [DataRow("remove-restore-id-files")]
    [DataRow("remove-restore-directories")]
    [DataRow("nested-directory-ABA")]
    [DataRow("directory-ABA-files")]
    public void Selected_settings_reject_ambiguous_identifiers_and_each_transient_selection_mutation(string scenario)
    {
        string root = CreateTempDirectory();
        try
        {
            string path = WriteSelectedSettingsFixture(root, string.Empty);
            var document = XDocument.Load(path);
            var row = document.Descendants("setting").Single();
            var originalDirectories = new XElement(XDocument.Load(Path.Combine(root, "data", "settings.xml"))
                .Descendants("setting").Single().Element("customdatadirectorynames")!);
            string later = Path.Combine(Path.GetDirectoryName(path)!, "amend_z_settings.xml");
            switch (scenario)
            {
                case "same-id": row.Add(new XElement("id", SettingsId)); break;
                case "name":
                    row.Element("id")!.Remove();
                    row.Add(new XElement("name", "A"), new XElement("name", "B"));
                    break;
                case "isidnode":
                    row.Add(new XElement("private-mechanic",
                        new XElement("key", new XAttribute("isidnode", true), "A"), new XElement("key", "A")));
                    break;
                case "remove-restore-id-files":
                    File.WriteAllText(later, document.ToString(SaveOptions.DisableFormatting));
                    row.Element("id")!.SetAttributeValue("amendoperation", "REMOVE");
                    break;
                case "remove-restore-directories":
                    row.Add(new XElement("customdatadirectorynames", new XAttribute("amendoperation", "REMOVE")),
                        originalDirectories);
                    break;
                case "nested-directory-ABA":
                    row.Add(new XElement("customdatadirectorynames", new XElement("customdatadirectoryname",
                        new XElement("order", new XAttribute("amendoperation", "REPLACE"), "1"),
                        new XElement("order", new XAttribute("amendoperation", "REPLACE"), "0"))));
                    break;
                case "directory-ABA-files":
                    row.Add(originalDirectories);
                    File.WriteAllText(later, document.ToString(SaveOptions.DisableFormatting));
                    originalDirectories.Descendants("order").Single().Value = "1";
                    break;
            }
            document.Save(path);
            Assert.IsNull(CreateContext(root, SelectedSettingsCharacterXml()), scenario);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Selected_settings_compose_supported_value_operations_against_the_original_selection()
    {
        string root = CreateTempDirectory();
        try
        {
            string path = WriteSelectedSettingsFixture(root,
                "<buildpoints amendoperation=\"APPEND\">0</buildpoints>"
                + "<karmacost amendoperation=\"RECURSE\"><karmaattribute amendoperation=\"REPLACE\">7</karmaattribute></karmacost>"
                + "<temporary amendoperation=\"ADDNODE\">value</temporary><temporary amendoperation=\"REMOVE\"/>"
                + "<private-mechanic amendoperation=\"ADDNODE\">retained</private-mechanic>");
            string basePath = Path.Combine(root, "data", "settings.xml");
            var baseline = XDocument.Load(basePath);
            var original = baseline.Descendants("setting").Single();
            original.SetElementValue("name", "Original selected profile");
            baseline.Save(basePath);
            var replacement = new XElement(original);
            replacement.SetElementValue("name", "Replacement display name");
            replacement.SetElementValue("buildpoints", "30");
            string directory = Path.GetDirectoryName(path)!;
            new XDocument(new XElement("chummer", new XElement("settings", replacement)))
                .Save(Path.Combine(directory, "override_settings.xml"));
            File.WriteAllText(Path.Combine(directory, "custom_settings.xml"),
                $"<chummer><settings><setting><id>{SettingsId}</id><buildpoints>999</buildpoints></setting></settings></chummer>");
            // The selected identity also anchors name matching, even after a legitimate name value edit.
            File.WriteAllText(Path.Combine(directory, "amend_z_settings.xml"),
                "<chummer><settings><setting><name>Original selected profile</name>"
                + "<maxskillratingcreate>4</maxskillratingcreate></setting></settings></chummer>");
            var context = CreateContext(root, SelectedSettingsCharacterXml())!;
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationSourceProfile(out var profile));
            Assert.AreEqual((int?)300, profile.BuildPoints);
            Assert.IsTrue(context.TryResolveCreationAttributePolicy(out var attributes));
            Assert.AreEqual(7, attributes!.KarmaAttribute);
            Assert.IsTrue(context.TryResolveCreationSkillsAuthority(out var skills));
            Assert.IsTrue(skills.IsAuthoritative, string.Join(",", skills.Blockers));
            Assert.AreEqual(4, skills.MaxActiveSkillRatingCreate);
            Assert.IsTrue(context.TryResolveCareerSettingsProfile(out string xml, out _));
            var effective = XElement.Parse(xml);
            Assert.AreEqual(SettingsId, effective.Element("id")!.Value);
            Assert.AreEqual("Original selected profile", effective.Element("name")!.Value);
            Assert.IsNull(effective.Element("temporary"));
            Assert.AreEqual("retained", effective.Element("private-mechanic")!.Value);
            Assert.IsTrue(XNode.DeepEquals(original.Element("customdatadirectorynames"), effective.Element("customdatadirectorynames")));
            Assert.AreEqual(profile.RawProfileInputsDigest, attributes.RawProfileInputsDigest);
            Assert.AreEqual(profile.RawProfileInputsDigest, skills.RawProfileInputsDigest);
            Assert.IsTrue(context.TryResolveCreationSourceProfile(out var repeated));
            Assert.AreEqual((int?)300, repeated.BuildPoints);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("operation")]
    [DataRow("xpath")]
    [DataRow("regex")]
    [DataRow("profile")]
    [DataRow("directories")]
    [DataRow("duplicate")]
    [DataRow("files")]
    [DataRow("nodes")]
    public void Selected_settings_fail_closed_for_unsupported_syntax_redirection_ambiguity_and_bounds(string scenario)
    {
        string root = CreateTempDirectory();
        try
        {
            string path = WriteSelectedSettingsFixture(root, "<maxskillratingcreate>4</maxskillratingcreate>");
            var document = XDocument.Load(path);
            var row = document.Descendants("setting").Single();
            var field = row.Element("maxskillratingcreate")!;
            switch (scenario)
            {
                case "operation": field.SetAttributeValue("amendoperation", "MULTIPLY"); break;
                case "xpath": field.SetAttributeValue("xpathfilter", "true()"); break;
                case "regex": field.SetAttributeValue("amendoperation", "REGEXREPLACE"); field.SetAttributeValue("regexpattern", ".*"); break;
                case "profile": row.SetAttributeValue("amendoperation", "REPLACE"); row.Element("id")!.Remove(); break;
                case "directories": row.Add(new XElement("customdatadirectorynames", new XAttribute("amendoperation", "REMOVE"))); break;
                case "duplicate": row.Parent!.Add(new XElement(row)); break;
                case "nodes": row.Add(Enumerable.Range(0, CharacterCreationEffectivePolicyContext.MaximumSettings + 1).Select(_ => new XElement("extra", "value"))); break;
                case "files":
                    for (int index = 0; index < CharacterCreationEffectivePolicyContext.MaximumSources; index++)
                        File.Copy(path, Path.Combine(Path.GetDirectoryName(path)!, $"amend_{index:D3}_settings.xml"));
                    break;
            }
            document.Save(path);
            Assert.IsNull(CreateContext(root, SelectedSettingsCharacterXml()));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Selected_settings_preserve_unsupported_mechanics_and_invalid_caps_without_default_substitution()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteSelectedSettingsFixture(root, "<alternatemetatypeattributekarma>True</alternatemetatypeattributekarma>"
                + "<maxskillratingcreate>101</maxskillratingcreate>");
            var context = CreateContext(root, SelectedSettingsCharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationAttributePolicy(out var attributes));
            Assert.IsTrue(attributes!.AlternateMetatypeAttributeKarma);
            Assert.IsTrue(context.TryResolveCreationSkillsAuthority(out var skills));
            Assert.IsFalse(skills.IsAuthoritative);
            CollectionAssert.Contains(skills.Blockers.ToArray(), CharacterCreationEffectivePolicyContext.SkillLimitsUnsupported);
            Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var policy));
            var cap = policy!.Settings.Single(row => row.SettingId == CharacterCreationEffectivePolicyContext.ActiveLimit);
            Assert.AreEqual((int?)101, cap.IntegerValue);
            Assert.AreEqual(CharacterCreationPolicyDisposition.Unsupported, cap.Disposition);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("bytes")]
    [DataRow("addition")]
    [DataRow("removal")]
    public void Selected_settings_bind_changed_policy_and_keep_source_ABA_closed(string change)
    {
        string root = CreateTempDirectory();
        try
        {
            string path = WriteSelectedSettingsFixture(root, "<maxskillratingcreate>4</maxskillratingcreate>");
            string original = File.ReadAllText(path);
            string added = Path.Combine(Path.GetDirectoryName(path)!, "amend_z_settings.xml");
            var context = CreateContext(root, SelectedSettingsCharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var before));
            if (change == "bytes") File.WriteAllText(path, original.Replace(">4<", ">5<", StringComparison.Ordinal));
            else if (change == "addition") File.WriteAllText(added, original.Replace(">4<", ">5<", StringComparison.Ordinal));
            else File.Delete(path);
            Assert.IsFalse(context.TryResolveCreationEffectivePolicy(out _));
            var fresh = CreateContext(root, SelectedSettingsCharacterXml())!;
            Assert.IsTrue(fresh.TryResolveCreationEffectivePolicy(out var changed));
            Assert.AreNotEqual(before!.ProfileInputsDigest, changed!.ProfileInputsDigest);
            Assert.AreNotEqual(before.PolicyDigest, changed.PolicyDigest);
            Assert.AreEqual((int?)(change == "removal" ? 6 : 5),
                changed.Settings.Single(row => row.SettingId == CharacterCreationEffectivePolicyContext.ActiveLimit).IntegerValue);
            File.WriteAllText(path, original);
            if (File.Exists(added)) File.Delete(added);
            Assert.IsFalse(context.TryResolveCreationEffectivePolicy(out _));
            Assert.IsFalse(fresh.TryResolveCreationEffectivePolicy(out _));
            Assert.IsTrue(CreateContext(root, SelectedSettingsCharacterXml())!.TryResolveCreationEffectivePolicy(out var restored));
            Assert.AreEqual(before.PolicyDigest, restored!.PolicyDigest);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Profiles_without_selected_settings_keep_the_original_framed_digest_and_detached_values()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty, "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>");
            WriteSkillsAuthorityFixture(root);
            byte[] bytes = File.ReadAllBytes(Path.Combine(root, "data", "settings.xml"));
            static string Frames(params byte[][] inputs)
            {
                using var stream = new MemoryStream();
                using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
                    foreach (byte[] input in inputs) { writer.Write((long)input.Length); writer.Write(input); }
                return "sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream.ToArray())).ToLowerInvariant();
            }
            string raw = Frames(System.Text.Encoding.UTF8.GetBytes("base"), bytes);
            string expected = Frames(System.Text.Encoding.UTF8.GetBytes(raw), System.Text.Encoding.UTF8.GetBytes(SettingsId));
            var context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var policy));
            Assert.AreEqual(expected, policy!.ProfileInputsDigest);
            Assert.AreEqual(CharacterCreationEffectivePolicyContext.SchemaV1, policy.Schema);
            Assert.IsNull(policy.Consumers);
            Assert.IsTrue(context.TryResolveCareerSettingsProfile(out string xml, out _));
            Assert.IsTrue(XNode.DeepEquals(new XElement("settings", XDocument.Load(Path.Combine(root, "data", "settings.xml"))
                .Descendants("setting").Single().Nodes()), XElement.Parse(xml)));
            Assert.IsTrue(CreateContext(root, CharacterXml())!.TryResolveCreationEffectivePolicy(out var cold));
            Assert.AreEqual(System.Text.Json.JsonSerializer.Serialize(policy), System.Text.Json.JsonSerializer.Serialize(cold));
        }
        finally { DeleteTempDirectory(root); }
    }

    private static string SelectedSettingsCharacterXml() => CharacterXml(
        "<customdatadirectorynames><directoryname>PolicyPack</directoryname></customdatadirectorynames>");

    private static string WriteSelectedSettingsFixture(string root, string fields)
    {
        WriteBaseContent(root,
            "<customdatadirectoryname><directoryname>PolicyPack</directoryname><order>0</order><enabled>True</enabled></customdatadirectoryname>",
            "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
            + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable><sumtoten>10</sumtoten>");
        WritePriorityFixture(root);
        WriteSkillsAuthorityFixture(root);
        string directory = Path.Combine(root, "customdata", "PolicyPack");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "amend_settings.xml");
        File.WriteAllText(path, $"<chummer><settings><setting><id>{SettingsId}</id>{fields}</setting></settings></chummer>");
        return path;
    }

    [TestMethod]
    [DataRow("", "", true)]
    [DataRow("maxskillratingcreate", "6", true)]
    [DataRow("maxskillratingcreate", "4", true)]
    [DataRow("maxskillratingcreate", "7", true)]
    [DataRow("maxskillrating", "4", true)]
    [DataRow("maxknowledgeskillratingcreate", "7", true)]
    [DataRow("maxknowledgeskillrating", "4", true)]
    [DataRow("maxskillratingcreate", "8", true)]
    [DataRow("maxknowledgeskillratingcreate", "8", true)]
    [DataRow("maxskillratingcreate", "101", false)]
    [DataRow("maxknowledgeskillratingcreate", "101", false)]
    [DataRow("maxskillratingcreate", "invalid", false)]
    [DataRow("maxskillratingcreate", "duplicate", false)]
    public void Effective_policy_never_normalizes_differing_point_funded_skill_caps(string field, string value, bool supported)
    {
        foreach (string method in new[] { CharacterCreationBuildMethods.Priority, CharacterCreationBuildMethods.SumToTen })
        {
            string root = CreateTempDirectory();
            try
            {
                WriteBaseContent(root, string.Empty, $"<buildmethod>{method}</buildmethod><buildpoints>25</buildpoints>"
                    + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable><sumtoten>10</sumtoten>");
                WritePriorityFixture(root);
                WriteSkillsAuthorityFixture(root);
                string path = Path.Combine(root, "data", "settings.xml");
                var document = XDocument.Load(path);
                var settings = document.Descendants("setting").Single();
                if (value == "duplicate") settings.Add(new XElement(field, 6), new XElement(field, 6));
                else if (field.Length != 0) settings.Add(new XElement(field, value));
                foreach (string cost in new[] { "karmanewactiveskill", "karmaimproveactiveskill", "karmanewknowledgeskill",
                             "karmaimproveknowledgeskill", "karmanewskillgroup", "karmaimproveskillgroup", "karmaspecialization", "karmaknospecialization" })
                    settings.Element("karmacost")!.Add(new XElement(cost, 2));
                document.Save(path);
                var context = CreateContext(root, CharacterXml())!;
                Assert.IsTrue(context.TryResolveCreationSkillsAuthority(out var authority));
                Assert.AreEqual(supported, authority.IsAuthoritative, string.Join(",", authority.Blockers));
                if (!supported) CollectionAssert.Contains(authority.Blockers.ToArray(), CharacterCreationEffectivePolicyContext.SkillLimitsUnsupported);
                // Reading optional Karma must not change point-funded admission or normalize either cap.
                bool karmaResolved = context.TryResolveCreationPrioritySkillKarmaPolicy(out var karma);
                Assert.AreEqual(value is not ("invalid" or "duplicate"), karmaResolved);
                Assert.IsTrue(context.TryResolveCreationSkillsAuthority(out var repeated));
                Assert.AreEqual(authority.AuthorityDigest, repeated.AuthorityDigest);
                Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var policy));
                var active = policy!.Settings.Single(row => row.SettingId == CharacterCreationEffectivePolicyContext.ActiveLimit);
                var knowledge = policy.Settings.Single(row => row.SettingId == CharacterCreationEffectivePolicyContext.KnowledgeLimit);
                if (supported)
                {
                    Assert.AreEqual(CharacterCreationPolicyDisposition.Effective, active.Disposition);
                    Assert.AreEqual(CharacterCreationPolicyDisposition.Effective, knowledge.Disposition);
                    Assert.AreEqual((int?)authority.MaxActiveSkillRatingCreate, active.IntegerValue);
                    Assert.AreEqual((int?)authority.MaxKnowledgeSkillRatingCreate, knowledge.IntegerValue);
                    if (int.TryParse(value, out int configured))
                        Assert.AreEqual((int?)configured,
                            (field.Contains("knowledge", StringComparison.Ordinal) ? knowledge : active).IntegerValue);
                    Assert.AreEqual(authority.MaxActiveSkillRatingCreate, authority.MaxSkillGroupRatingCreate);
                }
                else
                {
                    var changed = field.Contains("knowledge", StringComparison.Ordinal) ? knowledge : active;
                    Assert.AreEqual(CharacterCreationPolicyDisposition.Unsupported, changed.Disposition);
                    if (int.TryParse(value, out int configured)) Assert.AreEqual((int?)configured, changed.IntegerValue);
                }
                Assert.AreEqual(CharacterCreationEffectivePolicyContext.ComputeDigest(policy), policy.PolicyDigest);
            }
            finally { DeleteTempDirectory(root); }
        }
    }

    [TestMethod]
    public void Effective_policy_classifies_imported_settings_missing_books_and_unimplemented_domains_without_exporting_values()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty, "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>");
            WriteSkillsAuthorityFixture(root);
            string path = Path.Combine(root, "data", "settings.xml");
            var document = XDocument.Load(path);
            var settings = document.Descendants("setting").Single();
            settings.Element("books")!.Remove();
            settings.Add(new XElement("private-imported-name", new XElement("private-key", "private-value /private/path")));
            document.Save(path);
            Assert.IsTrue(CreateContext(root, CharacterXml())!.TryResolveCreationEffectivePolicy(out var policy));
            Assert.AreEqual(CharacterCreationPolicyDisposition.Missing, policy!.Domains.Single(row => row.Domain == CharacterCreationPolicyDomain.Books).Disposition);
            Assert.AreEqual(CharacterCreationPolicyDisposition.Missing, policy.Domains.Single(row => row.Domain == CharacterCreationPolicyDomain.Errata).Disposition);
            Assert.AreEqual(CharacterCreationPolicyDisposition.Missing, policy.Domains.Single(row => row.Domain == CharacterCreationPolicyDomain.CharacterMechanics).Disposition);
            Assert.IsTrue(policy.Settings.Skip(3).All(row => row.Disposition == CharacterCreationPolicyDisposition.Unsupported && row.IntegerValue is null));
            string json = System.Text.Json.JsonSerializer.Serialize(policy);
            Assert.IsFalse(json.Contains("private-", StringComparison.Ordinal));
            Assert.IsFalse(json.Contains(root, StringComparison.Ordinal));
            Assert.IsFalse(json.Contains("<setting", StringComparison.Ordinal));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("rules")]
    [DataRow("books")]
    [DataRow("profile")]
    [DataRow("amend")]
    [DataRow("global-amend")]
    [DataRow("global-manifest")]
    public void Effective_policy_identity_tracks_same_profile_changed_bytes_and_rejects_source_ABA(string changedSource)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root,
                "<customdatadirectoryname><directoryname>PolicyPack</directoryname><order>0</order><enabled>True</enabled></customdatadirectoryname>",
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>");
            WriteSkillsAuthorityFixture(root);
            string custom = Path.Combine(root, "customdata", "PolicyPack");
            Directory.CreateDirectory(custom);
            string amend = Path.Combine(custom, "custom_unimplemented.xml");
            File.WriteAllText(amend, "<chummer><unimplemented>one</unimplemented></chummer>");
            string overlays = Path.Combine(root, "overlays");
            WriteOverlay(overlays, "policy-overlay", 1, 4);
            string xml = CharacterXml("<customdatadirectorynames><directoryname>PolicyPack</directoryname></customdatadirectorynames>");
            var context = CreateContext(root, xml, overlays)!;
            Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var before));
            Assert.AreEqual(CharacterCreationPolicyDisposition.Unsupported, before!.Domains.Single(row => row.Domain == CharacterCreationPolicyDomain.Amendments).Disposition);
            string path = changedSource switch
            {
                "rules" => Path.Combine(root, "data", "skills.xml"),
                "amend" => amend,
                "global-amend" => Path.Combine(overlays, "policy-overlay", "data", "cyberware.fragment.xml"),
                "global-manifest" => Path.Combine(overlays, "policy-overlay", "manifest.json"),
                _ => Path.Combine(root, "data", "settings.xml")
            };
            byte[] original = File.ReadAllBytes(path);
            if (changedSource == "books")
            {
                var document = XDocument.Load(path);
                document.Descendants("books").Single().Add(new XElement("book", "RF"));
                document.Save(path);
            }
            else File.AppendAllText(path, changedSource == "global-manifest" ? "\n " : "<!-- changed policy bytes -->");
            Assert.IsFalse(context.TryResolveCreationEffectivePolicy(out _));
            Assert.IsTrue(CreateContext(root, xml, overlays)!.TryResolveCreationEffectivePolicy(out var changed));
            Assert.AreEqual(before.SettingsProfileId, changed!.SettingsProfileId);
            Assert.AreNotEqual(before.PolicyDigest, changed.PolicyDigest);
            if (changedSource == "books") CollectionAssert.Contains(changed.EnabledSourcebooks.ToArray(), "RF");
            File.WriteAllBytes(path, original);
            Assert.IsFalse(context.TryResolveCreationEffectivePolicy(out _), "Restored bytes cannot revive a poisoned source observation.");
            Assert.IsTrue(CreateContext(root, xml, overlays)!.TryResolveCreationEffectivePolicy(out var restored));
            Assert.AreEqual(before.PolicyDigest, restored!.PolicyDigest);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(SettingsId)]
    [DataRow(CharacterCreationBootstrapProfiles.PrioritySettingsProfileId)]
    [DataRow(CharacterCreationBootstrapProfiles.SumToTenSettingsProfileId)]
    [DataRow(CharacterCreationBootstrapProfiles.KarmaSettingsProfileId)]
    [DataRow(CharacterCreationBootstrapProfiles.LifeModulesSettingsProfileId)]
    public void Career_settings_profile_reads_exact_canonical_children_without_UI_defaults(string id)
    {
        string root = FindCoreRoot();
        var context = CreateContext(root, $"<character><settings>{id}</settings></character>")!;
        Assert.IsTrue(context.TryResolveCareerSettingsProfile(out string xml, out string authority));
        XElement canonical = XDocument.Load(Path.Combine(root, "Chummer", "data",
                CharacterCreationBootstrapProfiles.SettingsSourceFile(id)))
            .Root!.Element("settings")!.Elements("setting").Single(row => row.Element("id")?.Value == id);
        var expected = new XElement("settings", canonical.Nodes());
        Assert.IsTrue(XNode.DeepEquals(expected, XElement.Parse(xml)));
        StringAssert.Contains(authority, id);
        StringAssert.Contains(authority, xml);
        XElement.Parse(xml).Element("karmacost")!.Remove();
        Assert.IsTrue(context.TryResolveCareerSettingsProfile(out string reread, out string reauthority));
        Assert.AreEqual(xml, reread, "The returned document must be detached from retained source authority.");
        Assert.AreEqual(authority, reauthority);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("unknown")]
    [DataRow("duplicate")]
    [DataRow("structured")]
    public void Career_settings_profile_never_substitutes_another_profile(string scenario)
    {
        string selection = scenario switch
        {
            "missing" => "",
            "unknown" => "<settings>not-a-profile</settings>",
            "duplicate" => $"<settings>{SettingsId}</settings><settings>{SettingsId}</settings>",
            _ => $"<settings><id>{SettingsId}</id></settings>"
        };
        var context = CreateContext(FindCoreRoot(), $"<character>{selection}</character>");
        if (context is null) return;
        Assert.IsFalse(context.TryResolveCareerSettingsProfile(out string xml, out string authority));
        Assert.AreEqual("", xml);
        Assert.AreEqual("", authority);
    }

    [TestMethod]
    public void Career_settings_profile_rejects_drift_and_does_not_revive_after_ABA()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            string path = Path.Combine(root, "data", "settings.xml");
            byte[] original = File.ReadAllBytes(path);
            var context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCareerSettingsProfile(out string before, out string beforeAuthority));
            var changed = XDocument.Load(path);
            changed.Root!.Element("settings")!.Element("setting")!.Add(new XElement("career-test", "changed"));
            changed.Save(path);
            Assert.IsFalse(context.TryResolveCareerSettingsProfile(out _, out _));
            var fresh = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(fresh.TryResolveCareerSettingsProfile(out string after, out string afterAuthority));
            Assert.AreNotEqual(before, after);
            Assert.AreNotEqual(beforeAuthority, afterAuthority);
            File.WriteAllBytes(path, original);
            Assert.IsFalse(context.TryResolveCareerSettingsProfile(out _, out _), "A poisoned context cannot revive.");
            Assert.IsFalse(fresh.TryResolveCareerSettingsProfile(out _, out _));
            Assert.IsTrue(CreateContext(root, CharacterXml())!.TryResolveCareerSettingsProfile(out string restored, out _));
            Assert.AreEqual(before, restored);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("none")]
    [DataRow("disabled")]
    [DataRow("empty-key")]
    public void Unselected_custom_catalogs_are_not_part_of_the_profile_source_graph(string selection)
    {
        string root = CreateTempDirectory();
        try
        {
            string customSetting = selection switch
            {
                "disabled" => "<customdatadirectoryname><directoryname>Unused</directoryname><enabled>False</enabled></customdatadirectoryname>",
                "empty-key" => "<customdatadirectoryname><directoryname> </directoryname><enabled>True</enabled></customdatadirectoryname>",
                _ => string.Empty
            };
            WriteBaseContent(root, customSetting,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable><sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            for (int i = 0; i < 55; i++)
            {
                string directory = Path.Combine(root, "customdata", i == 0 ? "Unused" : $"Unused-{i}");
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, "manifest.xml"),
                    "<manifest><guid>4b3a4c48-d2af-4e46-9d27-9f06eab83c0c</guid><version>1.0</version></manifest>");
            }
            var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
            using var operation = resolver.CreateOperationScope();
            var context = operation.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var before));
            Assert.IsTrue(before.IsAuthoritative, string.Join(",", before.Blockers));
            Assert.IsFalse(resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadsByPath.Keys
                .Any(path => Path.GetFileName(path) == "manifest.xml"),
                "A profile with no enabled custom key must not capture and repeatedly validate unused manifests.");

            File.WriteAllText(Path.Combine(root, "customdata", "Unused", "manifest.xml"), "not XML");
            Directory.CreateDirectory(Path.Combine(root, "customdata", "Added but not enabled"));
            Assert.AreSame(context, operation.TryCreateContext(CharacterXml()));
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var after));
            Assert.AreEqual(System.Text.Json.JsonSerializer.Serialize(before), System.Text.Json.JsonSerializer.Serialize(after),
                "An unselected custom directory cannot alter profile authority.");
            Assert.IsFalse(resolver.LastSourceInputSnapshotDiagnostics.SourceDriftDetected);
            Assert.IsNull(operation.TryCreateContext(CharacterXml(
                "<customdatadirectorynames><directoryname>Unused</directoryname></customdatadirectorynames>")),
                "Saved custom selections must still match the live profile exactly.");
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Unselected_custom_fast_path_rejects_profile_activation_and_keeps_ABA_poisoned()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root,
                "<customdatadirectoryname><directoryname>Unused</directoryname><enabled>False</enabled></customdatadirectoryname>");
            string custom = Path.Combine(root, "customdata", "Unused");
            Directory.CreateDirectory(custom);
            string manifest = Path.Combine(custom, "manifest.xml");
            File.WriteAllText(manifest,
                "<manifest><guid>4b3a4c48-d2af-4e46-9d27-9f06eab83c0c</guid><version>1.0</version></manifest>");
            string path = Path.Combine(root, "data", "settings.xml");
            string original = File.ReadAllText(path);
            var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
            using var operation = resolver.CreateOperationScope();
            var context = operation.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationSourceProfile(out _));
            File.WriteAllText(path, original.Replace("<enabled>False</enabled>", "<enabled>True</enabled>", StringComparison.Ordinal));
            Assert.IsNull(operation.TryCreateContext(CharacterXml()), "Profile activation requires fresh source admission.");
            Assert.IsFalse(context.TryResolveCreationSourceProfile(out _));
            string selectedXml = CharacterXml("<customdatadirectorynames><directoryname>Unused</directoryname></customdatadirectorynames>");
            var fresh = resolver.TryCreateContext(selectedXml);
            Assert.IsNotNull(fresh);
            Assert.IsTrue(fresh.TryResolveCreationSourceProfile(out _));
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadsByPath.ContainsKey(manifest));
            File.WriteAllText(manifest, "not XML");
            Assert.IsFalse(fresh.TryResolveCreationSourceProfile(out _), "Activated manifests must still be revalidated.");
            Assert.IsNull(resolver.TryCreateContext(selectedXml), "Malformed activated manifest must fail closed.");
            File.WriteAllText(path, original);
            Assert.IsNull(operation.TryCreateContext(CharacterXml()), "Restoring profile bytes cannot revive a poisoned operation.");
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("name", true)]
    [DataRow("guid", false)]
    [DataRow("whitespace", true)]
    [DataRow("duplicate-name", false)]
    [DataRow("duplicate-id", false)]
    [DataRow("replace-overlay", false)]
    [DataRow("merge-overlay", false)]
    [DataRow("dtd", false)]
    public void Priority_racial_selected_source_read_preserves_reference_and_overlay_rules(string scenario, bool enabled)
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "priorities.xml", "metatypes.xml", "skills.xml", "qualities.xml");
            string qualityPath = Path.Combine(root, "data", "qualities.xml");
            string metatypePath = Path.Combine(root, "data", "metatypes.xml");
            var qualityDocument = XDocument.Load(qualityPath);
            var quality = qualityDocument.Root!.Element("qualities")!.Elements("quality")
                .Single(row => row.Element("name")?.Value == "Low-Light Vision");
            var metatypes = XDocument.Load(metatypePath);
            if (scenario is "guid" or "duplicate-id" or "whitespace")
            {
                foreach (var row in metatypes.Root!.Element("metatypes")!.Elements("metatype")
                             .Where(row => row.Element("name")?.Value is "Elf" or "Ork"))
                    row.Element("qualities")!.Element("positive")!.Element("quality")!.Value =
                        scenario == "whitespace" ? "  Low-Light Vision  " : quality.Element("id")!.Value;
                metatypes.Save(metatypePath);
            }
            if (scenario.StartsWith("duplicate-", StringComparison.Ordinal))
            {
                var duplicate = new XElement(quality);
                if (scenario == "duplicate-name") duplicate.Element("id")!.Value = Guid.NewGuid().ToString("D");
                else duplicate.Element("name")!.Value = "Another quality with same identity";
                quality.AddAfterSelf(duplicate);
                qualityDocument.Save(qualityPath);
            }
            var overlays = new List<ContentOverlayPack>();
            if (scenario.EndsWith("-overlay", StringComparison.Ordinal))
            {
                string overlayData = Path.Combine(root, "overlay", "data");
                Directory.CreateDirectory(overlayData);
                quality.Element("bonus")!.Add(new XElement("unknown-effect"));
                qualityDocument.Save(Path.Combine(overlayData, "qualities.xml"));
                overlays.Add(new("racial", "Racial test", Path.Combine(root, "overlay"), overlayData,
                    Path.Combine(root, "overlay", "lang"), 1, true,
                    scenario == "replace-overlay" ? ContentOverlayModes.ReplaceFile : ContentOverlayModes.MergeCatalog,
                    string.Empty));
            }
            if (scenario == "dtd")
                File.WriteAllText(qualityPath, "<!DOCTYPE chummer [<!ENTITY test 'value'>]><chummer><qualities>&test;</qualities></chummer>");
            var resolver = new FileSystemCharacterSourceDataResolver(new MutableContentOverlayCatalogService(
                Path.Combine(root, "data"), Path.Combine(root, "lang"), overlays));
            var context = resolver.TryCreateContext(CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var authority));
            var options = authority.Options.SelectMany(row => row.HeritageOptions)
                .Where(row => row.MetatypeName is "Elf" or "Ork"
                    && row.MetavariantSourceId is null && row.MetavariantName is null).ToArray();
            Assert.IsNotEmpty(options);
            Assert.IsTrue(options.All(row => row.IsEnabled == enabled), scenario + ": "
                + string.Join(",", authority.Blockers) + " / "
                + string.Join(";", options.Select(row => row.MetatypeName + ":" + row.MetavariantName + ":" + string.Join(",", row.Blockers))));
            Assert.IsTrue(options.All(row => enabled ? row.RacialQualitySources is { Count: 1 } : row.RacialQualitySources is null));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(SettingsId)]
    [DataRow(CanonicalSumToTenSettingsId)]
    public void Heritage_projection_allocation_and_exact_authority(string settingsId)
    {
        string xml = $"<character><settings>{settingsId}</settings></character>";
        var warmup = CreateContext(FindCoreRoot(), xml)!;
        Assert.IsTrue(warmup.TryResolveCreationPrerequisiteAuthority(out var expected));
        var context = CreateContext(FindCoreRoot(), xml)!;
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var actual));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(System.Text.Json.JsonSerializer.Serialize(expected),
            System.Text.Json.JsonSerializer.Serialize(actual));
        Assert.IsTrue(actual.IsAuthoritative, string.Join(",", actual.Blockers));
        Console.WriteLine($"heritage-projection settings={settingsId} allocated={allocated} digest={actual.AuthorityDigest}");
        // Baseline repeatedly parses each metatype for every rank (~36 MB).
        // Measure a fresh source context, not the detached projection cache.
        Assert.IsLessThan(31_000_000L, allocated,
            $"Fresh prerequisite projection allocated {allocated:N0} bytes.");
    }

    [TestMethod]
    public void Heritage_projection_keeps_attribute_collections_independent_between_ranks()
    {
        var context = CreateContext(FindCoreRoot(), CharacterXml())!;
        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var authority));
        var humans = authority.Options.SelectMany(option => option.HeritageOptions)
            .Where(option => option.MetatypeName == "Human" && option.MetavariantName is null).ToArray();
        Assert.HasCount(5, humans);
        for (int i = 1; i < humans.Length; i++)
            Assert.AreNotSame(humans[0].Attributes, humans[i].Attributes);
        var expected = humans[1].Attributes.ToArray();
        ((CharacterCreationMetatypeAttributeProjection[])humans[0].Attributes)[0] =
            new CharacterCreationMetatypeAttributeProjection("BOD", 999, 999, 999);
        CollectionAssert.AreEqual(expected, humans[1].Attributes.ToArray());
        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var fresh));
        Assert.IsTrue(fresh.Options.SelectMany(option => option.HeritageOptions)
            .Where(option => option.MetatypeName == "Human" && option.MetavariantName is null)
            .All(option => option.Attributes[0].Minimum != 999));
    }

    [TestMethod]
    [DataRow("duplicate")]
    [DataRow("whitespace")]
    [DataRow("nested")]
    [DataRow("attribute")]
    [DataRow("negative")]
    [DataRow("missing")]
    [DataRow("movement")]
    [DataRow("halves")]
    public void Heritage_projection_keeps_malformed_shared_source_disabled(string mutation)
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "priorities.xml", "metatypes.xml", "skills.xml");
            string path = Path.Combine(root, "data", "metatypes.xml");
            XDocument source = LoadDigestSource(path);
            XElement human = source.Root!.Element("metatypes")!.Elements("metatype")
                .Single(node => node.Element("name")?.Value == "Human");
            XElement minimum = human.Element("bodmin")!;
            switch (mutation)
            {
                case "duplicate": human.Add(new XComment("separated duplicate"), new XElement(minimum)); break;
                case "whitespace": minimum.Value = " 1"; break;
                case "nested": minimum.ReplaceNodes(new XElement("value", "1")); break;
                case "attribute": minimum.SetAttributeValue("extra", "1"); break;
                case "negative": minimum.Value = "-1"; break;
                case "missing": minimum.Remove(); break;
                case "movement": human.Add(new XElement("walk", "1/1/1")); break;
                case "halves": human.Add(new XElement("halveattributepoints", new XElement("invalid"))); break;
            }
            source.Save(path);
            var context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var authority));
            var humans = authority.Options.SelectMany(option => option.HeritageOptions)
                .Where(option => option.MetatypeName == "Human" && option.MetavariantName is null).ToArray();
            Assert.HasCount(5, humans);
            Assert.IsTrue(humans.All(option => !option.IsEnabled
                && option.Blockers.Contains(CharacterCreationPrerequisiteBlockers.HeritageSelectionUnsupported)));
            AssertHeritageNodeDigests(authority, LoadDigestSource(Path.Combine(root, "data", "priorities.xml")), source);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Creation_qualities_source_serialization_preserves_consecutive_node_boundaries()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteQualityCostPolicyFixture(root, string.Empty, string.Empty);
            var rows = Enumerable.Range(1, 12).Select(index => XElement.Parse(
                $"<quality xml:space=\"{(index % 2 == 0 ? "preserve" : "default")}\" xmlns:p=\"urn:fixture:{index}\">"
                + $"<id>50000000-0000-0000-0000-{index:D12}</id><name>Zoë &amp; 東京 😀</name>"
                + "<category>Positive</category><karma>1</karma><nolevels/><source>SR5</source><page>1</page><bonus/>"
                + "<p:note a=\"x&#x9;y&#xA;z&#xD;\"><![CDATA[<content & data>]]></p:note>"
                + (index == 6 ? "<large>" + new string('x', 65_537) + "</large>" : "")
                + "<!-- retained --><?fixture retained?><empty/><empty></empty></quality>", LoadOptions.PreserveWhitespace)).ToArray();
            File.WriteAllText(Path.Combine(root, "data", "qualities.xml"),
                new XElement("chummer", new XElement("qualities", rows)).ToString(SaveOptions.DisableFormatting));
            var expected = rows.ToDictionary(row => Guid.Parse(row.Element("id")!.Value),
                row => row.ToString(SaveOptions.DisableFormatting));
            System.Threading.Tasks.Parallel.For(0, 4, _ =>
            {
                var context = CreateContext(root, CharacterXml())!;
                Assert.IsTrue(context.TryResolveCreationQualitiesAuthority(out var authority));
                Assert.AreEqual(rows.Length, authority.Options.Count);
                foreach (var option in authority.Options)
                {
                    Assert.AreEqual(expected[option.SourceId], option.SourceNodeXml);
                    Assert.AreEqual(CharacterCreationQualitiesRules.ComputeSourceNodeDigest(expected[option.SourceId]),
                        option.SourceNodeDigest);
                    Assert.AreEqual(CharacterCreationQualitiesRules.ComputeOptionDigest(option), option.OptionDigest);
                }
                Assert.AreEqual(CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority), authority.AuthorityDigest);
            });
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Creation_qualities_source_serialization_allocation_budget()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteQualityCostPolicyFixture(root, string.Empty, string.Empty);
            const int count = 512;
            File.WriteAllText(Path.Combine(root, "data", "qualities.xml"),
                "<chummer><qualities>" + string.Concat(Enumerable.Range(1, count).Select(index =>
                    $"<quality><id>50000000-0000-0000-0000-{index:D12}</id><name>Fixture {index}</name>"
                    + "<category>Positive</category><karma>1</karma><nolevels/><source>SR5</source><page>1</page><bonus/></quality>"))
                + "</qualities></chummer>");
            Assert.IsTrue(CreateContext(root, CharacterXml())!.TryResolveCreationQualitiesAuthority(out _));
            // Fresh context: this must measure a real cold projection, not cache reuse.
            var context = CreateContext(root, CharacterXml())!;
            long before = GC.GetAllocatedBytesForCurrentThread();
            Assert.IsTrue(context.TryResolveCreationQualitiesAuthority(out var authority));
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.AreEqual(count, authority.Options.Count);
            Assert.IsTrue(authority.Options.All(option => option.IsSelectable));
            Console.WriteLine($"quality-catalog rows={count} allocated={allocated} digest={authority.AuthorityDigest}");
            // Not a timing assertion: fresh per-row XML buffers alone push
            // this small catalog above the budget (18 MB before reuse).
            Assert.IsLessThan(15_500_000L, allocated,
                $"Quality source projection allocated {allocated:N0} bytes.");
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Prerequisite_xml_writer_preserves_standalone_bytes_and_independent_node_scopes()
    {
        XElement[] nodes = Enumerable.Range(0, 12).Select(index => XElement.Parse(
            $"<catalog xmlns:p=\"urn:outer:{index}\"><metatype xml:space=\"{(index % 2 == 0 ? "preserve" : "default")}\">\n"
            + "<name>Zoë &amp; 東京 😀</name><empty/><empty></empty>"
            + $"<p:note a=\"x&#x9;y&#xA;z&#xD;\"><![CDATA[<content & data>]]></p:note>"
            + $"<nested xmlns=\"urn:default:{index}\"><p:child xmlns:p=\"urn:inner:{index}\"/></nested>"
            + (index == 5 ? "<large>" + new string('x', 65_537) + "</large>" : "")
            + "<!-- comment --><?fixture retained?>\r\n</metatype></catalog>", LoadOptions.PreserveWhitespace)
            .Element("metatype")!).Concat(new[] { XElement.Parse("<metatype><name>Small</name></metatype>") }).ToArray();
        string[] expected = nodes.Select(node => node.ToString(SaveOptions.DisableFormatting)).ToArray();
        System.Threading.Tasks.Parallel.For(0, 4, _ =>
        {
            using var writer = new CharacterCreationPrerequisiteAuthorityProjector.SourceXmlWriter();
            string[] serialized = nodes.Select(writer.Serialize).ToArray();
            CollectionAssert.AreEqual(expected, serialized);
            // Reuse must not retain the previous fragment's namespaces or
            // whitespace mode, nor mutate source trees/earlier returned strings.
            CollectionAssert.AreEqual(expected, nodes.Select(writer.Serialize).ToArray());
            CollectionAssert.AreEqual(expected, serialized);
        });
        CollectionAssert.AreEqual(expected, nodes.Select(node => node.ToString(SaveOptions.DisableFormatting)).ToArray());
    }

    [TestMethod]
    public void Prerequisite_xml_writer_does_not_allocate_new_buffers_for_every_child()
    {
        const int count = 1024;
        XElement node = XElement.Parse("<metavariant><name>Fixture</name><value>1</value><karma>0</karma></metavariant>");
        string expected = node.ToString(SaveOptions.DisableFormatting);
        using (var warmup = new CharacterCreationPrerequisiteAuthorityProjector.SourceXmlWriter())
            Assert.AreEqual(expected, warmup.Serialize(node));
        long before = GC.GetAllocatedBytesForCurrentThread();
        string[] results = new string[count];
        using (var writer = new CharacterCreationPrerequisiteAuthorityProjector.SourceXmlWriter())
            for (int i = 0; i < count; i++) results[i] = writer.Serialize(node);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsTrue(results.All(result => result == expected));
        // Allocation, not timing: fresh per-child XML writer buffers alone
        // exceed this deliberately loose budget for a small fragment.
        Assert.IsLessThan(count * 4096L, allocated,
            $"Prerequisite source serialization allocated {allocated:N0} bytes.");
    }

    [TestMethod]
    public void Magic_catalog_preserves_raw_node_hash_normalized_payload_and_admission()
    {
        const string id = "d39cb2a3-879e-4e74-b399-505825be2acf";
        const string inputs = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        foreach (string kind in new[] { "tradition", "stream", "adept-power", "spell", "complex-form" })
        foreach (string space in new[] { "", " xml:space=\"preserve\"" })
        foreach (bool bookEnabled in new[] { true, false })
        foreach (bool unsupported in new[] { false, true })
        {
            // Streams use <tradition> rows too. Preserve each real source
            // element while retaining deliberately unsupported digest payloads.
            string element = kind switch
            {
                "tradition" or "stream" => "tradition",
                "adept-power" => "power",
                "complex-form" => "complexform",
                _ => "spell"
            };
            string raw = $"<{element}{space} xmlns:extra=\"urn:fixture\">\n  <id>{id}</id>\n"
                + "  <name>Zoë &amp; 東京 😀</name>\n  <!-- retained -->\n"
                + "  <source>SR5</source>\n  <page>123</page>\n"
                + "  <category>Combat</category><points>0.5</points><levels>False</levels>"
                + "<drain>BOD + WIL</drain><extra:note> escaped &lt;value&gt; </extra:note>"
                + (unsupported ? "<required><quality>Unresolved</quality></required>" : "")
                + $"\n</{element}>";
            XElement row = XElement.Parse(raw, LoadOptions.PreserveWhitespace);
            string serialized = row.ToString(SaveOptions.DisableFormatting);
            string canonical = XElement.Parse(serialized, LoadOptions.None).ToString(SaveOptions.DisableFormatting);
            var blockers = new System.Collections.Generic.List<string>();
            var options = CharacterCreationMagicResonanceAuthorityProjector.ProjectCatalog(
                [row], kind, inputs, bookEnabled ? ["sr5"] : [], blockers);
            Assert.AreEqual(0, blockers.Count);
            Assert.AreEqual(1, options.Length);
            var option = options[0];
            Assert.AreEqual(CharacterCreationMagicResonanceDigest.Compute(new
            {
                Schema = $"chummer.sr5.standard_priority_magic_resonance_{kind}_source.v1",
                EffectiveInputsDigest = inputs, SourceId = id, RawNode = serialized
            }), option.SourceNodeDigest);
            Assert.AreEqual(canonical, option.CanonicalSourceXml);
            Assert.AreEqual(CharacterCreationMagicResonanceDigest.ComputeUtf8(canonical), option.CanonicalSourceXmlDigest);
            if (space.Length == 0)
                Assert.AreNotEqual(serialized, canonical, "The raw digest must not silently bind normalized XML.");
            Assert.AreEqual(kind, option.Identity.Kind);
            Assert.AreEqual(id, option.Identity.SourceId);
            Assert.AreEqual("Zoë & 東京 😀", option.Name);
            // Namespace metadata and non-power fields in this shared digest
            // fixture are outside the supported adept-power grammar.
            bool semanticsUnsupported = unsupported || kind == "adept-power";
            Assert.AreEqual(bookEnabled && !semanticsUnsupported, option.IsEnabled);
            var expected = new System.Collections.Generic.List<string>();
            if (!bookEnabled) expected.Add(CharacterCreationMagicResonanceBlockers.OptionDisabled);
            if (semanticsUnsupported) expected.Add(CharacterCreationMagicResonanceBlockers.OptionSemanticsUnsupported);
            CollectionAssert.AreEquivalent(expected.ToArray(), option.Blockers.ToArray());
            CharacterCreationMagicResonanceAuthorityProjector.ProjectCatalog([row, row], kind, inputs, ["SR5"], blockers);
            CollectionAssert.Contains(blockers, CharacterCreationMagicResonanceBlockers.AuthorityUnavailable);

            if (kind == "adept-power" && space.Length == 0 && !unsupported)
            {
                // Exercise supported power admission with both enabled and
                // disabled books, alongside every original digest fixture.
                string powerRaw = $"<power>\n  <id>{id}</id>\n"
                    + "  <name>Zoë &amp; 東京 😀</name>\n  <!-- retained -->\n"
                    + "  <source>SR5</source>\n  <page>123</page>\n"
                    + "  <points>0.5</points><levels>False</levels>\n</power>";
                XElement powerRow = XElement.Parse(powerRaw, LoadOptions.PreserveWhitespace);
                string powerSerialized = powerRow.ToString(SaveOptions.DisableFormatting);
                string powerCanonical = XElement.Parse(powerSerialized, LoadOptions.None).ToString(SaveOptions.DisableFormatting);
                var powerBlockers = new System.Collections.Generic.List<string>();
                var powers = CharacterCreationMagicResonanceAuthorityProjector.ProjectCatalog(
                    [powerRow], kind, inputs, bookEnabled ? ["sr5"] : [], powerBlockers);
                Assert.HasCount(0, powerBlockers);
                Assert.HasCount(1, powers);
                var power = powers[0];
                Assert.AreEqual(kind, power.Identity.Kind);
                Assert.AreEqual(id, power.Identity.SourceId);
                Assert.AreEqual("Zoë & 東京 😀", power.Name);
                Assert.AreEqual(bookEnabled, power.IsEnabled);
                CollectionAssert.AreEquivalent(bookEnabled ? System.Array.Empty<string>()
                    : new[] { CharacterCreationMagicResonanceBlockers.OptionDisabled }, power.Blockers.ToArray());
                Assert.AreEqual(CharacterCreationMagicResonanceDigest.Compute(new
                {
                    Schema = $"chummer.sr5.standard_priority_magic_resonance_{kind}_source.v1",
                    EffectiveInputsDigest = inputs, SourceId = id, RawNode = powerSerialized
                }), power.SourceNodeDigest);
                Assert.AreNotEqual(powerSerialized, powerCanonical);
                Assert.AreEqual(powerCanonical, power.CanonicalSourceXml);
                Assert.AreEqual(CharacterCreationMagicResonanceDigest.ComputeUtf8(powerCanonical), power.CanonicalSourceXmlDigest);
            }
        }
    }

    [TestMethod]
    public void Separate_mystic_magic_capability_uses_exact_metatype_bounds_only_when_enabled()
    {
        const string inputs = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        XElement metatype = XDocument.Load(Path.Combine(FindCoreRoot(), "Chummer", "data", "metatypes.xml"))
            .Root!.Element("metatypes")!.Elements("metatype").Single(row => row.Element("name")?.Value == "Human");
        foreach (bool enabled in new[] { false, true })
        {
            string settings = $"<setting><id>{SettingsId}</id><priorityspellsasadeptpowers>True</priorityspellsasadeptpowers>"
                + $"<mysadeptsecondmagattribute>{enabled}</mysadeptsecondmagattribute>"
                + "<karmacost><karmamysadpp>5</karmamysadpp></karmacost></setting>";
            Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(SettingsId, inputs, settings, out var policy));
            var context = new CharacterCreationMagicResonanceProjectionContext(
                SettingsProfileId: SettingsId, PrerequisiteAuthority: CharacterCreationPrerequisiteAuthority.Unavailable,
                PrioritiesInputsDigest: inputs, MetatypesInputsDigest: inputs, TraditionsInputsDigest: inputs,
                StreamsInputsDigest: inputs, PowersInputsDigest: inputs, SpellsInputsDigest: inputs,
                ComplexFormsInputsDigest: inputs, QualitiesInputsDigest: inputs, GearInputsDigest: inputs,
                CustomDataInputsDigest: inputs, EnabledSourcebooks: ["SR5"], SourceAnchorIds: ["metatypes.xml"], Blockers: [])
            { MysticAdeptPowerPointPolicy = policy };
            var authority = CharacterCreationMagicResonanceAuthorityProjector.Project(
                [metatype], [], [], [], [], [], [], [], context);
            var capability = authority.Metatypes.Single();
            if (!enabled)
            {
                Assert.IsNull(capability.SeparateMagicAttribute);
                continue;
            }
            Assert.IsNotNull(capability.SeparateMagicAttribute);
            Assert.AreEqual(new CharacterCreationMetatypeAttributeProjection("MAGAdept",
                int.Parse(metatype.Element("magmin")!.Value, System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(metatype.Element("magmax")!.Value, System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(metatype.Element("magaug")!.Value, System.Globalization.CultureInfo.InvariantCulture)),
                capability.SeparateMagicAttribute);
            foreach (bool duplicate in new[] { false, true })
            {
                var malformed = new XElement(metatype);
                if (duplicate) malformed.Add(new XElement(malformed.Element("magmax")!));
                else malformed.SetElementValue("magmax", "MAG + 1");
                var rejected = CharacterCreationMagicResonanceAuthorityProjector.Project(
                    [malformed], [], [], [], [], [], [], [], context).Metatypes.Single();
                Assert.IsNull(rejected.SeparateMagicAttribute);
                Assert.AreNotEqual(capability.SourceNodeDigest, rejected.SourceNodeDigest);
            }
        }
    }

    [TestMethod]
    public void Magic_catalog_keeps_each_rows_xml_scope_and_parallel_projection_isolated()
    {
        const string inputs = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        XElement[] rows = Enumerable.Range(0, 16).Select(index =>
            XElement.Parse($"<catalog xmlns:p=\"urn:outer:{index}\"><spell xml:space=\"{(index % 2 == 0 ? "preserve" : "default")}\">\n"
                + $"<id>10000000-0000-0000-0000-{index:D12}</id><name>Fixture {index}</name>"
                + "<source>SR5</source><page>1</page><category>Combat</category>\n"
                + $"<p:note marker=\"a&#x9;b&#xA;c&#xD;d\"> left <![CDATA[<東京 & Zoë>]]> right\r\n</p:note>"
                + $"<nested xmlns=\"urn:nested:{index}\"><empty/><empty></empty><p:child xmlns:p=\"urn:inner:{index}\"/></nested>"
                + (index == 7 ? "<large>" + new string('z', 65_537) + "</large>" : "")
                + "<!-- retained --><?fixture retained?>\n</spell></catalog>", LoadOptions.PreserveWhitespace)
                .Element("spell")!).ToArray();
        string[] originals = rows.Select(row => row.ToString(SaveOptions.DisableFormatting)).ToArray();
        string[] canonicals = originals.Select(raw => XElement.Parse(raw, LoadOptions.None)
            .ToString(SaveOptions.DisableFormatting)).ToArray();

        // Independent projections may run simultaneously, but never share
        // writer state or retain a preceding row's namespaces/xml:space/data,
        // including when a large fragment is followed by a small one.
        System.Threading.Tasks.Parallel.For(0, 8, _ =>
        {
            var blockers = new System.Collections.Generic.List<string>();
            var options = CharacterCreationMagicResonanceAuthorityProjector.ProjectCatalog(
                rows, "spell", inputs, ["SR5"], blockers);
            Assert.IsEmpty(blockers);
            Assert.HasCount(rows.Length, options);
            for (int index = 0; index < rows.Length; index++)
            {
                string id = rows[index].Element("id")!.Value;
                var option = options.Single(candidate => candidate.Identity.SourceId == id);
                Assert.AreEqual(originals[index], rows[index].ToString(SaveOptions.DisableFormatting),
                    "Projection must not change the source tree.");
                Assert.AreEqual(CharacterCreationMagicResonanceDigest.ComputeSourceNodeDigest(
                    "spell", inputs, id, originals[index]), option.SourceNodeDigest);
                Assert.AreEqual(canonicals[index], option.CanonicalSourceXml);
                Assert.AreEqual(CharacterCreationMagicResonanceDigest.ComputeUtf8(canonicals[index]),
                    option.CanonicalSourceXmlDigest);
                Assert.IsTrue(option.IsEnabled);
            }
        });
    }

    [TestMethod]
    public void Magic_catalog_does_not_allocate_xml_writer_buffers_for_every_row()
    {
        const int count = 128;
        XElement[] rows = Enumerable.Range(0, count).Select(index => XElement.Parse(
            $"<spell><id>20000000-0000-0000-0000-{index:D12}</id><name>Fixture {index}</name>"
            + "<source>SR5</source><page>1</page><category>Combat</category></spell>"))
            .ToArray();
        var blockers = new System.Collections.Generic.List<string>();
        CharacterCreationMagicResonanceAuthorityProjector.ProjectCatalog(rows, "spell", "fixture", ["SR5"], blockers);
        blockers.Clear();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var result = CharacterCreationMagicResonanceAuthorityProjector.ProjectCatalog(
            rows, "spell", "fixture", ["SR5"], blockers);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"Magic catalog allocated {allocated:N0} bytes for {count} small rows.");
        Assert.HasCount(count, result);
        Assert.IsEmpty(blockers);
        // A loose allocation ceiling, not a wall-clock test. The old pair of
        // per-row writers alone exhausts this budget before useful projection.
        Assert.IsLessThan(count * 32_768L, allocated,
            $"Catalog projection allocated {allocated:N0} bytes for {count} small rows.");
    }

    private const string SettingsId = "223a11ff-80e0-428b-89a9-6ef1c243b8b6";
    private const string CanonicalLifeModuleSettingsId = "8a31af6d-7137-4284-872b-7d8087e156c6";
    private const string CanonicalSumToTenSettingsId = "3509a807-68ee-4c18-b7d5-b130313b4b77";
    private const string CanonicalImprovedSumToTenSettingsId = "2ef9b098-4cd2-4c2b-8f3d-76164e3f4f8e";
    private const string CanonicalStreetScumSettingsId = "4c34a8ed-2888-410c-afda-024475fa3c76";
    private const string QualityLevelId = "50000000-0000-0000-0000-000000000001";
    private const string CanonicalPrioritiesDigest =
        "sha256:4b41936b90fdd84a00b060585542eed8eb4d2045eeda1940c1c8a95af3eb91d1";
    private const string CanonicalMetatypesDigest =
        "sha256:ccee5dfabb8d0e193aa980e9905822a0f94fb9bb8093c162f5b694a974946425";
    private const string VehicleModId = "f89a112e-600a-4278-8731-9b14cf3737c9";

    private static string FoundationEffectsCharacterXml =>
        $"<character><settings>{CanonicalLifeModuleSettingsId}</settings>"
        + "<buildmethod>LifeModule</buildmethod><created>False</created><ruleset>sr5</ruleset></character>";

    [TestMethod]
    public void Source_byte_revalidation_uses_only_its_owned_read_buffer()
    {
        string directory = CreateTempDirectory();
        try
        {
            string path = Path.Combine(directory, "source-input.bin");
            byte[] expected = Enumerable.Range(0, 1024).Select(index => (byte)(index % 251)).ToArray();
            File.WriteAllBytes(path, expected);
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic;
            var type = typeof(FileSystemCharacterSourceDataResolver).GetNestedType("SourceInputSnapshot", flags)!;
            // Reflection does not bind omitted optional constructor arguments.
            object snapshot = Activator.CreateInstance(type, [null, false, false, null, null])!;
            var read = type.GetMethod("ReadValidationBytes", flags | System.Reflection.BindingFlags.Instance)!
                .CreateDelegate<Func<string, byte[], bool>>(snapshot);
            for (int i = 0; i < 8; i++) Assert.IsTrue(read(path, expected));
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 256; i++) Assert.IsTrue(read(path, expected));
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"Source revalidation warm allocation: {allocated:N0} bytes for 256 reads.");
            Assert.IsTrue(allocated < 256 * 2048,
                $"Validation allocated {allocated:N0} bytes despite owning a pooled read buffer.");
            var diagnostics = (FileSystemCharacterSourceDataResolver.SourceInputSnapshotDiagnostics)
                type.GetMethod("Diagnostics")!.Invoke(snapshot, null)!;
            Assert.AreEqual(264, diagnostics.ValidationReadCount);
            Assert.AreEqual(264L * expected.Length, diagnostics.ValidationBytesRead);
            Assert.IsFalse(read(path, expected[..^1]), "A trailing byte must still be rejected.");
            Assert.IsFalse(read(path, [.. expected, 0]), "Truncation must still be rejected.");
            byte[] changed = expected.ToArray();
            changed[^1] ^= 1;
            Assert.IsFalse(read(path, changed), "A same-length final-byte change must still be rejected.");
            Assert.IsTrue(read(path, expected));
        }
        finally { DeleteTempDirectory(directory); }
    }

    [TestMethod]
    public void Source_target_lookup_copies_only_the_selected_admitted_row()
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext(FoundationEffectsCharacterXml)!;
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.NonPublic;
        var inputs = context.GetType().GetField("_sourceInputs", flags)!.GetValue(context)!;
        var resolve = context.GetType().GetMethods(flags)
            .Single(method => method.Name == "TryResolveTarget" && method.GetParameters().Length == 6);
        var enter = inputs.GetType().GetMethod("Enter", Type.EmptyTypes)!;
        XElement? ReadRow(string id = CanonicalLifeModuleSettingsId)
        {
            object?[] args = ["settings.xml", new[] { "settings" }, "setting", id, string.Empty, null];
            Assert.IsTrue((bool)resolve.Invoke(context, args)!);
            return (XElement?)args[5];
        }

        // Isolate copying from the mandatory byte admission tested separately.
        using var admission = (IDisposable)enter.Invoke(inputs, null)!;
        var first = ReadRow()!;
        Assert.IsNotNull(first);
        string expected = first.ToString(SaveOptions.DisableFormatting);
        string settingsPath = resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadsByPath.Keys
            .Single(path => Path.GetFileName(path) == "settings.xml");
        var captured = XDocument.Load(settingsPath);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var legacy = new XDocument(captured);
        long legacyBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(legacy);
        ReadRow();
        before = GC.GetAllocatedBytesForCurrentThread();
        var second = ReadRow()!;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"Selected settings row warm allocation: {allocated}; full document: {legacyBytes}.");
        Assert.IsTrue(allocated < legacyBytes / 4,
            $"One selected setting allocated {allocated:N0}, whole catalog {legacyBytes:N0}.");
        Assert.AreNotSame(first, second);
        Assert.IsNull(second.Parent);
        Assert.IsNull(second.Document);
        first.RemoveNodes();
        second.SetElementValue("name", "caller mutation");
        Assert.AreEqual(expected, ReadRow()!.ToString(SaveOptions.DisableFormatting));
        Assert.IsNull(ReadRow(Guid.Empty.ToString("D")), "A missing target must stay missing.");
        Assert.AreEqual(expected, ReadRow()!.ToString(SaveOptions.DisableFormatting));
    }

    [TestMethod]
    public void Source_target_enumeration_transfers_detached_rows_without_a_second_catalog_copy()
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext(FoundationEffectsCharacterXml)!;
        Assert.IsTrue(context.TryResolveCreationLifeModuleTalents(out _));
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.NonPublic;
        var inputs = context.GetType().GetField("_sourceInputs", flags)!.GetValue(context)!;
        var enumerate = context.GetType().GetMethod("TryEnumerateTargets", flags)!;
        var enter = inputs.GetType().GetMethod("Enter", Type.EmptyTypes)!;
        XElement[] ReadRows(params string[] containers)
        {
            object?[] arguments = ["qualities.xml", containers.Length == 0 ? new[] { "qualities" } : containers, "quality", null];
            Assert.IsTrue((bool)enumerate.Invoke(context, arguments)!);
            return (XElement[])arguments[3]!;
        }

        // Enter once, as the resolver does, to measure only XML projection, not
        // the separately tested mandatory live-byte admission around it.
        using var admission = (IDisposable)enter.Invoke(inputs, null)!;
        var first = ReadRows();
        string[] expected = first.Select(row => row.ToString(SaveOptions.DisableFormatting)).ToArray();
        Assert.IsTrue(first.Length > 100);
        var captured = new XDocument(new XElement("chummer",
            new XElement("qualities", first.Select(row => new XElement(row)))));
        long before = GC.GetAllocatedBytesForCurrentThread();
        var legacyDocument = new XDocument(captured);
        var legacyRows = legacyDocument.Root!.Element("qualities")!.Elements("quality")
            .Select(row => new XElement(row)).ToArray();
        long legacyBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(legacyRows);

        ReadRows(); // Warm reflection and collection implementation paths.
        before = GC.GetAllocatedBytesForCurrentThread();
        var second = ReadRows();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsTrue(allocated < legacyBytes * 0.75,
            $"Enumeration allocated {allocated:N0}; two catalog copies {legacyBytes:N0}.");
        Assert.IsTrue(first.All(row => row.Parent is null && row.Document is null));
        Assert.IsTrue(second.All(row => row.Parent is null && row.Document is null));
        Assert.AreNotSame(first[0], second[0]);
        first[0].SetElementValue("name", "caller mutation");
        second[^1].RemoveNodes();
        CollectionAssert.AreEqual(expected, ReadRows().Select(row => row.ToString(SaveOptions.DisableFormatting)).ToArray(),
            "Returned target mutations must not reach the retained source snapshot.");
        var repeated = ReadRows("qualities", "qualities");
        CollectionAssert.AreEqual(expected.Concat(expected).ToArray(),
            repeated.Select(row => row.ToString(SaveOptions.DisableFormatting)).ToArray());
        Assert.AreNotSame(repeated[0], repeated[expected.Length]);
        Assert.IsTrue(repeated.All(row => row.Parent is null && row.Document is null));
    }

    [TestMethod]
    public void Life_foundation_effect_authorities_reuse_only_the_exact_admitted_snapshot()
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext(FoundationEffectsCharacterXml)!;
        Assert.IsTrue(context.TryResolveCreationFoundationEffectSources(out var first));
        Assert.IsNotNull(first);
        var equalBeforeCompilation = first with { };
        int hashBeforeCompilation = first.GetHashCode();
        string wireBeforeCompilation = System.Text.Json.JsonSerializer.Serialize(first);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.IsTrue(first.TryCreateAuthorities(out var skills, out var qualities, out var levels, out string digest));
        long coldBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(equalBeforeCompilation, first, "Compilation must not alter record equality.");
        Assert.AreEqual(hashBeforeCompilation, first.GetHashCode());
        Assert.AreEqual(wireBeforeCompilation, System.Text.Json.JsonSerializer.Serialize(first));

        int validations = resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;
        Assert.IsTrue(context.TryResolveCreationFoundationEffectSources(out var second));
        Assert.IsNotNull(second);
        Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validations);
        before = GC.GetAllocatedBytesForCurrentThread();
        Assert.IsTrue(second.TryCreateAuthorities(out var warmSkills, out var warmQualities, out var warmLevels, out string warmDigest));
        long warmBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"foundation-authorities cold-bytes={coldBytes} warm-bytes={warmBytes}");
        Assert.IsTrue(warmBytes < coldBytes / 10,
            $"Repeated authority compilation allocated {warmBytes:N0} bytes versus {coldBytes:N0} cold.");
        Assert.AreEqual(digest, warmDigest);
        Assert.AreSame(skills, warmSkills);
        Assert.AreSame(qualities, warmQualities);
        Assert.AreSame(levels, warmLevels);
        Assert.IsTrue(qualities!.TryResolveExact("Uncouth", out var binding));
        Assert.IsTrue(qualities.TryGetDefinition(binding!, out var definition, out string nodeDigest));
        string expectedDefinition = definition!.ToString();
        definition.RemoveNodes();
        Assert.IsTrue(warmQualities!.TryGetDefinition(binding!, out definition, out string rereadDigest));
        Assert.AreEqual(expectedDefinition, definition!.ToString());
        Assert.AreEqual(nodeDigest, rereadDigest);
    }

    [TestMethod]
    [DataRow("profile-id")]
    [DataRow("profile-digest")]
    [DataRow("skills")]
    [DataRow("qualities")]
    [DataRow("levels")]
    [DataRow("books")]
    public void Life_foundation_effect_authority_copy_does_not_reuse_changed_record_inputs(string changed)
    {
        string root = FindCoreRoot();
        var context = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null)).TryCreateContext(FoundationEffectsCharacterXml)!;
        Assert.IsTrue(context.TryResolveCreationFoundationEffectSources(out var original));
        Assert.IsTrue(original!.TryCreateAuthorities(out var skills, out var qualities, out var levels, out string digest));
        var copy = original.CopyWithDetachedSourcebooks();
        var modified = changed switch
        {
            "profile-id" => copy with { SettingsProfileId = "different-profile" },
            "profile-digest" => copy with { ProfileInputsDigest = CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest("different") },
            "skills" => copy with { SkillsXml = copy.SkillsXml + "\n" },
            "qualities" => copy with { QualitiesXml = copy.QualitiesXml + "\n" },
            "levels" => copy with { QualityLevelsXml = copy.QualityLevelsXml + "\n" },
            _ => copy with { EnabledSourcebooks = new[] { "RF" } }
        };
        Assert.IsTrue(modified.TryCreateAuthorities(out var newSkills, out var newQualities, out var newLevels, out string newDigest));
        Assert.AreNotEqual(digest, newDigest);
        Assert.AreNotSame(skills, newSkills);
        Assert.AreNotSame(qualities, newQualities);
        Assert.AreNotSame(levels, newLevels);
        var independent = new CharacterCreationFoundationEffectSources(modified.SettingsProfileId,
            modified.ProfileInputsDigest, modified.EnabledSourcebooks, modified.SkillsXml,
            modified.QualitiesXml, modified.QualityLevelsXml);
        Assert.IsTrue(independent.TryCreateAuthorities(out _, out _, out _, out string independentDigest));
        Assert.AreEqual(independentDigest, newDigest);

        // A cache-bearing copy is not permission to accept malformed replacements.
        var invalid = changed switch
        {
            "profile-id" => copy with { SettingsProfileId = " " },
            "profile-digest" => copy with { ProfileInputsDigest = "not-a-digest" },
            "skills" => copy with { SkillsXml = "<chummer/>" },
            "qualities" => copy with { QualitiesXml = "<chummer/>" },
            "levels" => copy with { QualityLevelsXml = "<chummer/>" },
            _ => copy with { EnabledSourcebooks = new[] { " SR5 " } }
        };
        Assert.IsFalse(invalid.TryCreateAuthorities(out newSkills, out newQualities, out newLevels, out newDigest));
        Assert.IsNull(newSkills);
        Assert.IsNull(newQualities);
        Assert.IsNull(newLevels);
        Assert.AreEqual(string.Empty, newDigest);
        Assert.IsTrue(original.TryCreateAuthorities(out var retained, out _, out _, out newDigest));
        Assert.AreSame(skills, retained);
        Assert.AreEqual(digest, newDigest);
    }

    [TestMethod]
    public async Task Life_foundation_effect_authority_reuse_rechecks_mutable_books_and_serializes_first_compilation()
    {
        string root = FindCoreRoot();
        var context = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null)).TryCreateContext(FoundationEffectsCharacterXml)!;
        Assert.IsTrue(context.TryResolveCreationFoundationEffectSources(out var original));
        var books = new List<string> { "SR5" };
        var mutable = original! with { EnabledSourcebooks = books };
        var frozen = mutable.CopyWithDetachedSourcebooks();
        var calls = Enumerable.Range(0, 3).Select(_ => Task.Run(() =>
        {
            var copy = frozen.CopyWithDetachedSourcebooks();
            Assert.IsTrue(copy.TryCreateAuthorities(out var skills, out var qualities, out var levels, out var digest));
            return (skills, qualities, levels, digest);
        })).ToArray();
        var compiled = await Task.WhenAll(calls);
        foreach (var result in compiled)
        {
            Assert.AreSame(compiled[0].skills, result.skills);
            Assert.AreSame(compiled[0].qualities, result.qualities);
            Assert.AreSame(compiled[0].levels, result.levels);
            Assert.AreEqual(compiled[0].digest, result.digest);
        }
        Assert.IsTrue(mutable.TryCreateAuthorities(out var skillAuthority, out _, out _, out string before));
        Assert.IsTrue(skillAuthority!.TryResolveExactActive("Perception", out _));
        books[0] = "RF";
        Assert.IsTrue(mutable.TryCreateAuthorities(out skillAuthority, out _, out _, out string disabled));
        Assert.IsFalse(skillAuthority!.TryResolveExactActive("Perception", out _));
        Assert.AreNotEqual(before, disabled);
        Assert.IsTrue(frozen.TryCreateAuthorities(out skillAuthority, out _, out _, out string detached));
        Assert.IsTrue(skillAuthority!.TryResolveExactActive("Perception", out _));
        Assert.AreEqual(before, detached);
        books[0] = " SR5 ";
        Assert.IsFalse(mutable.TryCreateAuthorities(out _, out _, out _, out _));
    }

    [TestMethod]
    public void Life_foundation_effect_sources_reuse_exact_strings_without_rebuilding_xml_trees()
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext(FoundationEffectsCharacterXml)!;
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.IsTrue(context.TryResolveCreationFoundationEffectSources(out var first));
        long coldBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsNotNull(first);
        string expected = System.Text.Json.JsonSerializer.Serialize(first);
        int validations = resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;
        before = GC.GetAllocatedBytesForCurrentThread();
        Assert.IsTrue(context.TryResolveCreationFoundationEffectSources(out var second));
        long warmBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsNotNull(second);
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(second));
        Assert.AreNotSame(first, second);
        Assert.AreNotSame(first.EnabledSourcebooks, second.EnabledSourcebooks);
        Assert.IsTrue(((System.Collections.IList)second.EnabledSourcebooks).IsReadOnly);
        Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validations);
        Console.WriteLine($"foundation-effects cold-bytes={coldBytes} warm-bytes={warmBytes}");
        Assert.IsTrue(warmBytes < coldBytes / 4,
            $"Repeated effect-source projection allocated {warmBytes:N0} bytes versus {coldBytes:N0} cold.");
    }

    [TestMethod]
    [DataRow("skills.xml", false)]
    [DataRow("qualities.xml", false)]
    [DataRow("qualitylevels.xml", false)]
    [DataRow("skills.xml", true)]
    [DataRow("qualities.xml", true)]
    [DataRow("qualitylevels.xml", true)]
    public void Life_foundation_effect_sources_reuse_rejects_byte_drift_and_ABA(string fileName, bool weakIdentity)
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "priorities.xml", "metatypes.xml",
                "skills.xml", "qualities.xml", "qualitylevels.xml");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), null,
                useStrongChangeIdentity: !weakIdentity);
            var context = resolver.TryCreateContext(FoundationEffectsCharacterXml)!;
            Assert.IsTrue(context.TryResolveCreationFoundationEffectSources(out var first));
            string expected = System.Text.Json.JsonSerializer.Serialize(first);
            Assert.IsTrue(first!.TryCreateAuthorities(out _, out _, out _, out _));
            Assert.IsTrue(context.TryResolveCreationFoundationEffectSources(out _));
            string path = Path.Combine(root, "data", fileName);
            byte[] original = File.ReadAllBytes(path);
            DateTime timestamp = File.GetLastWriteTimeUtc(path);
            byte[] changed = original.ToArray();
            int whitespace = Array.IndexOf(changed, (byte)'\n');
            Assert.IsTrue(whitespace >= 0);
            changed[whitespace] = (byte)' ';
            File.WriteAllBytes(path, changed);
            File.SetLastWriteTimeUtc(path, timestamp);
            Assert.IsFalse(context.TryResolveCreationFoundationEffectSources(out var drifted));
            Assert.IsNull(drifted);
            File.WriteAllBytes(path, original);
            File.SetLastWriteTimeUtc(path, timestamp);
            Assert.IsFalse(context.TryResolveCreationFoundationEffectSources(out var restored));
            Assert.IsNull(restored, "A drifted context must not revive when its old bytes return.");
            var fresh = resolver.TryCreateContext(FoundationEffectsCharacterXml)!;
            Assert.IsTrue(fresh.TryResolveCreationFoundationEffectSources(out var current));
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(current));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Life_foundation_effect_sources_parallel_reads_remain_detached(bool warm)
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext(FoundationEffectsCharacterXml)!;
        if (warm) Assert.IsTrue(context.TryResolveCreationFoundationEffectSources(out _));
        var calls = Enumerable.Range(0, 3).Select(_ => Task.Run(() =>
        {
            Assert.IsTrue(context.TryResolveCreationFoundationEffectSources(out var result));
            Assert.IsNotNull(result);
            return result;
        })).ToArray();
        var results = await Task.WhenAll(calls);
        string expected = System.Text.Json.JsonSerializer.Serialize(results[0]);
        foreach (var result in results.Skip(1))
        {
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(result));
            Assert.AreNotSame(results[0], result);
            Assert.AreNotSame(results[0].EnabledSourcebooks, result.EnabledSourcebooks);
        }
    }

    [TestMethod]
    [DataRow("skills")]
    [DataRow("life-quality-policy")]
    [DataRow("life-talents")]
    [DataRow("gear")]
    [DataRow("life-magic")]
    [DataRow("lifestyles")]
    [DataRow("metatypes")]
    public void Creation_completion_projection_reuse_detaches_collections_and_avoids_full_reprojection(string kind)
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext($"<character><settings>{CanonicalLifeModuleSettingsId}</settings></character>")!;
        long before = GC.GetAllocatedBytesForCurrentThread();
        object first = ReadCompletionProjection(context, kind);
        long coldBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        string expected = System.Text.Json.JsonSerializer.Serialize(first);
        if (PoisonCompletionProjection(first))
            Assert.AreNotEqual(expected, System.Text.Json.JsonSerializer.Serialize(first));
        int validations = resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;

        before = GC.GetAllocatedBytesForCurrentThread();
        object second = ReadCompletionProjection(context, kind);
        long warmBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"Completion {kind}: cold={coldBytes}; warm={warmBytes} bytes.");
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(second));
        Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validations,
            "Reuse must still revalidate live source bytes, not just metadata.");
        Assert.IsTrue(warmBytes < coldBytes / (kind == "life-talents" ? 10 : 2),
            $"Repeated {kind} projection allocated {warmBytes:N0} bytes versus {coldBytes:N0} on first read.");
        if (kind == "metatypes")
            Assert.IsLessThan(250_000L, warmBytes,
                "A warm metatype lookup must not clone the full XML catalog (previously about 2.8 MB).");
        PoisonCompletionProjection(second);
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(context, kind)),
            "Neither the initial result nor a cache hit may expose the private projection.");
    }

    [TestMethod]
    [DataRow("skills")]
    [DataRow("life-talents")]
    [DataRow("life-magic")]
    public void Creation_completion_catalog_cache_retains_text_but_detaches_nested_collections(string kind)
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null));
        string characterXml = kind == "life-talents"
            ? FoundationEffectsCharacterXml.Replace(CanonicalLifeModuleSettingsId,
                "a75e2db7-54b3-4631-9d3a-e6c697a9018a", StringComparison.Ordinal)
            : FoundationEffectsCharacterXml;
        var context = resolver.TryCreateContext(characterXml)!;
        object first = ReadCompletionProjection(context, kind);
        string expected = System.Text.Json.JsonSerializer.Serialize(first);
        int validations = resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;
        long before = GC.GetAllocatedBytesForCurrentThread();
        object second = ReadCompletionProjection(context, kind);
        Console.WriteLine($"catalog-detached {kind}: warm-bytes={GC.GetAllocatedBytesForCurrentThread() - before}");
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(second));
        Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validations);
        Assert.AreNotSame(first, second);

        static void Detached<T>(IReadOnlyList<T> left, IReadOnlyList<T> right)
        {
            Assert.AreEqual(left.Count, right.Count);
            if (left.Count > 0) Assert.AreNotSame(left, right);
        }
        static void DetachedTalents(CharacterCreationLifeModuleTalentCatalog left,
            CharacterCreationLifeModuleTalentCatalog right)
        {
            Detached(left.SourceAnchorIds, right.SourceAnchorIds);
            Detached(left.Options, right.Options);
            Assert.AreNotSame(left.SkillUnlockChoices, right.SkillUnlockChoices);
            foreach (var pair in left.SkillUnlockChoices)
                Detached(pair.Value, right.SkillUnlockChoices[pair.Key]);
            foreach (var (row, other) in left.Options.Zip(right.Options))
            {
                Detached(row.SourceAnchorIds, other.SourceAnchorIds);
                Detached(row.Blockers, other.Blockers);
                Assert.AreSame(row.SourceNodeXml, other.SourceNodeXml);
                if (row.Restrictions is { } restrictions)
                {
                    Assert.IsNotNull(other.Restrictions);
                    Detached(restrictions.SpellCategories, other.Restrictions.SpellCategories);
                    Detached(restrictions.SpiritCategories, other.Restrictions.SpiritCategories);
                }
            }
        }
        if (first is CharacterCreationSkillsCatalog skills)
        {
            var copy = (CharacterCreationSkillsCatalog)second;
            Detached(skills.SourceAnchorIds, copy.SourceAnchorIds);
            Detached(skills.ActiveSkillSourceOrder, copy.ActiveSkillSourceOrder);
            Detached(skills.ActiveSkills, copy.ActiveSkills);
            Detached(skills.KnowledgeSkills, copy.KnowledgeSkills);
            Detached(skills.SkillGroups, copy.SkillGroups);
            foreach (var (row, other) in skills.ActiveSkills.Concat(skills.KnowledgeSkills)
                .Zip(copy.ActiveSkills.Concat(copy.KnowledgeSkills)))
            {
                Detached(row.SourceAnchorIds, other.SourceAnchorIds);
                Detached(row.Specializations, other.Specializations);
                Assert.AreSame(row.Name, other.Name, "Immutable catalog text must not be reparsed on reuse.");
            }
            foreach (var (row, other) in skills.SkillGroups.Zip(copy.SkillGroups))
            {
                Detached(row.SourceAnchorIds, other.SourceAnchorIds);
                Detached(row.MemberSkillSourceIds, other.MemberSkillSourceIds);
            }
        }
        else if (first is CharacterCreationLifeModuleTalentCatalog talents)
        {
            Assert.IsTrue(talents.Options.Any(option => option.Restrictions is not null),
                "Exercise detached spell/spirit choices, not just Mundane.");
            DetachedTalents(talents, (CharacterCreationLifeModuleTalentCatalog)second);
        }
        else
        {
            var magic = (CharacterCreationLifeModuleMagicCatalog)first;
            var copy = (CharacterCreationLifeModuleMagicCatalog)second;
            Detached(magic.SourceAnchorIds, copy.SourceAnchorIds);
            Detached(magic.Policy.SourceAnchorIds, copy.Policy.SourceAnchorIds);
            Detached(magic.Policy.PowerPointPolicy.SourceAnchorIds, copy.Policy.PowerPointPolicy.SourceAnchorIds);
            DetachedTalents(magic.Talents, copy.Talents);
            Assert.AreSame(magic.Policy.CanonicalSourceXml, copy.Policy.CanonicalSourceXml);
            Assert.AreSame(magic.Policy.PowerPointPolicy.CanonicalSourceXml, copy.Policy.PowerPointPolicy.CanonicalSourceXml);
            Detached(magic.Catalogs, copy.Catalogs);
            foreach (var (slice, otherSlice) in magic.Catalogs.Zip(copy.Catalogs))
            {
                Detached(slice.Options, otherSlice.Options);
                foreach (var (row, other) in slice.Options.Zip(otherSlice.Options))
                {
                    Detached(row.SourceAnchorIds, other.SourceAnchorIds);
                    Detached(row.Blockers, other.Blockers);
                    Assert.AreSame(row.CanonicalSourceXml, other.CanonicalSourceXml);
                }
            }
        }
        Assert.IsTrue(PoisonCompletionProjection(first));
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(second));
        Assert.IsTrue(PoisonCompletionProjection(second));
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(context, kind)));
    }

    [TestMethod]
    [DataRow("", true)]
    [DataRow("<rating /><minrating />", true)]
    [DataRow("<minrating>0</minrating>", true)]
    [DataRow("<rating>0</rating><minrating>0</minrating>", true)]
    [DataRow("<rating>0</rating>", true)]
    [DataRow("<rating>1</rating>", false)]
    [DataRow("<minrating>1</minrating>", false)]
    [DataRow("<rating>Rating</rating>", false)]
    [DataRow("<rating>0</rating><rating>0</rating>", false)]
    [DataRow("<rating value=\"0\" />", false)]
    [DataRow("<minrating><value>0</value></minrating>", false)]
    [DataRow("<rating> 0 </rating>", false)]
    public void Creation_unrated_gear_keeps_legacy_bounds_without_admitting_rated_or_malformed_sources(
        string bounds, bool selectable)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints><availability>12</availability>");
            const string sourceId = "a264a738-e447-4565-8156-82c83f3323c6";
            string sourceXml = $"<gear><id>{sourceId}</id><name>Unrated gear</name><category>General</category>"
                + bounds + "<avail>0</avail><cost>25</cost><source>SR5</source><page>450</page></gear>";
            File.WriteAllText(Path.Combine(root, "data", "gear.xml"),
                "<chummer><gears>" + sourceXml + "</gears></chummer>");
            var context = CreateContext(root, CharacterXml())!;
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationGearAuthority(out var authority));
            var option = authority.Options.Single();
            Assert.AreEqual(selectable, option.IsSelectable, string.Join(',', option.Blockers));
            Assert.AreEqual(XElement.Parse(sourceXml).ToString(SaveOptions.DisableFormatting), option.SourceNodeXml);
            Assert.AreEqual(selectable, CharacterCreationLegacySourceProjector.IsGearSourceProjectable(option.SourceNodeXml));
            if (!selectable)
            {
                CollectionAssert.Contains(option.Blockers.ToArray(), CharacterCreationGearBlockers.UnsupportedSemantics);
                return;
            }

            Assert.IsTrue(CharacterCreationGearRules.TryProjectBasket(
                [new(option.OptionId, 2)], authority, 100m, out var lines, out var budget, out var blockers),
                string.Join(',', blockers));
            Assert.AreEqual(50m, budget.BasketCost);
            var line = lines.Single();
            string digest = "sha256:" + new string('a', 64);
            Assert.IsFalse(CharacterCreationLegacySourceProjector.TryBuildGear(line, digest[7..], out _));
            Assert.IsTrue(CharacterCreationLegacySourceProjector.TryBuildGear(line, digest, out var saved));
            Assert.AreEqual(sourceId, saved.Element("sourceid")!.Value);
            Assert.AreEqual("0", saved.Element("rating")!.Value);
            Assert.AreEqual("2", saved.Element("qty")!.Value);
            Assert.IsTrue(CharacterCreationLegacySourceProjector.TryBuildGear(line, digest, out var replay));
            Assert.IsTrue(XNode.DeepEquals(saved, replay));
            Assert.IsFalse(CharacterCreationLegacySourceProjector.TryBuildGear(
                line with { SourceNodeXml = line.SourceNodeXml.Replace("<cost>25</cost>", "<cost>1</cost>") },
                digest, out _), "Source mutation must still fail the original digest check.");
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Creation_gear_cache_reuses_immutable_xml_but_detaches_every_collection()
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext(FoundationEffectsCharacterXml)!;
        Assert.IsTrue(context.TryResolveCreationGearAuthority(out var first));
        Assert.IsTrue(first.IsAuthoritative);
        string expected = System.Text.Json.JsonSerializer.Serialize(first);
        string[] originalXml = first.Options.Select(option => option.SourceNodeXml).ToArray();
        Assert.IsTrue(originalXml.Any(xml => xml.Length > 0));
        int validations = resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;
        PoisonCompletionProjection(first);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.IsTrue(context.TryResolveCreationGearAuthority(out var second));
        long warmBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"gear-detached warm-bytes={warmBytes}");
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(second));
        Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validations);
        Assert.AreNotSame(first, second);
        Assert.AreNotSame(first.Options, second.Options);
        Assert.AreNotSame(first.SourceAnchorIds, second.SourceAnchorIds);
        for (int index = 0; index < first.Options.Count; index++)
        {
            Assert.AreNotSame(first.Options[index], second.Options[index]);
            if (first.Options[index].SourceAnchorIds.Count > 0)
                Assert.AreNotSame(first.Options[index].SourceAnchorIds, second.Options[index].SourceAnchorIds);
            if (first.Options[index].Blockers.Count > 0)
                Assert.AreNotSame(first.Options[index].Blockers, second.Options[index].Blockers);
            Assert.AreSame(originalXml[index], second.Options[index].SourceNodeXml,
                "Immutable source XML must not be parsed and allocated again on a cache hit.");
        }
        PoisonCompletionProjection(second);
        Assert.IsTrue(context.TryResolveCreationGearAuthority(out var third));
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(third));
    }

    [TestMethod]
    [DataRow("settings.xml")]
    [DataRow("skills.xml")]
    [DataRow("weapons.xml")]
    [DataRow("qualities.xml")]
    [DataRow("gear.xml")]
    [DataRow("traditions.xml")]
    [DataRow("streams.xml")]
    [DataRow("powers.xml")]
    [DataRow("spells.xml")]
    [DataRow("complexforms.xml")]
    [DataRow("lifestyles.xml")]
    public void Creation_completion_projection_reuse_rejects_source_drift_and_ABA(string fileName)
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "priorities.xml", "metatypes.xml", "skills.xml", "weapons.xml", "qualities.xml",
                "gear.xml", "traditions.xml", "streams.xml", "powers.xml", "spells.xml", "complexforms.xml", "lifestyles.xml");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            string xml = $"<character><settings>{CanonicalLifeModuleSettingsId}</settings></character>";
            var context = resolver.TryCreateContext(xml)!;
            string skills = System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(context, "skills"));
            string policy = System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(context, "life-quality-policy"));
            string talents = System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(context, "life-talents"));
            string gear = System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(context, "gear"));
            string magic = System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(context, "life-magic"));
            string lifestyles = System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(context, "lifestyles"));
            string path = Path.Combine(root, "data", fileName);
            byte[] original = File.ReadAllBytes(path);
            DateTime timestamp = File.GetLastWriteTimeUtc(path);
            File.AppendAllText(path, "\n");
            Assert.IsFalse(context.TryResolveCreationSkillsCatalog(out _));
            Assert.IsFalse(context.TryResolveCreationLifeModuleQualitiesPolicy(out _));
            Assert.IsFalse(context.TryResolveCreationLifeModuleTalents(out _));
            Assert.IsFalse(context.TryResolveCreationLifeModuleMagicCatalog(out _));
            Assert.IsFalse(context.TryResolveCreationGearAuthority(out var driftedGear) && driftedGear.IsAuthoritative);
            Assert.IsFalse(context.TryResolveCreationLifestylesAuthority(out var driftedLifestyles) && driftedLifestyles.IsAuthoritative);
            File.WriteAllBytes(path, original);
            File.SetLastWriteTimeUtc(path, timestamp);
            Assert.IsFalse(context.TryResolveCreationSkillsCatalog(out _));
            Assert.IsFalse(context.TryResolveCreationLifeModuleQualitiesPolicy(out _));
            Assert.IsFalse(context.TryResolveCreationLifeModuleTalents(out _));
            Assert.IsFalse(context.TryResolveCreationLifeModuleMagicCatalog(out _));
            Assert.IsFalse(context.TryResolveCreationGearAuthority(out var restoredGear) && restoredGear.IsAuthoritative);
            Assert.IsFalse(context.TryResolveCreationLifestylesAuthority(out var restoredLifestyles) && restoredLifestyles.IsAuthoritative);
            var fresh = resolver.TryCreateContext(xml)!;
            Assert.AreEqual(skills, System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(fresh, "skills")));
            Assert.AreEqual(policy, System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(fresh, "life-quality-policy")));
            Assert.AreEqual(talents, System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(fresh, "life-talents")));
            Assert.AreEqual(gear, System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(fresh, "gear")));
            Assert.AreEqual(magic, System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(fresh, "life-magic")));
            Assert.AreEqual(lifestyles, System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(fresh, "lifestyles")));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(SettingsId, 3)]
    [DataRow(CanonicalSumToTenSettingsId, 3)]
    [DataRow(CanonicalLifeModuleSettingsId, 8)]
    [DataRow("fe7bb0d9-3cd9-4a75-825e-135b95a4f3ef", 5)]
    public void Metatype_catalog_cache_preserves_profiles_and_karma_base_bonuses(string profile, int options)
    {
        var context = CreateContext(FindCoreRoot(), $"<character><settings>{profile}</settings></character>")!;
        var first = (CharacterCreationMetatypeCatalogAuthority)ReadCompletionProjection(context, "metatypes");
        Assert.HasCount(options, first.Options);
        string expected = System.Text.Json.JsonSerializer.Serialize(first);
        (string Id, string Label)[] legacyMetatypes =
        [
            ("a53d885d-a4a4-443d-b6a6-b0a55b0a96c7", "Human"),
            ("b3259991-b315-4dbe-ae3c-51f71a1116e2", "Elf"),
            ("8ed6892f-88e6-42d0-a704-b805778ec13e", "Ork")
        ];
        bool usesKarmaBonuses = profile == CanonicalLifeModuleSettingsId
            || profile == "fe7bb0d9-3cd9-4a75-825e-135b95a4f3ef";
        (string Id, string Label)[] expectedMetatypes = usesKarmaBonuses
            ? [.. legacyMetatypes,
                ("08f2c9cc-f9f8-4f1a-9efb-63555af71788", "Dwarf"),
                ("77fa1ed8-f4e6-4763-9f0b-f125318b9782", "Troll")]
            : legacyMetatypes;
        const string pixieId = "2f51fff5-131a-465d-b054-b64d54059f28";
        if (profile == CanonicalLifeModuleSettingsId)
            expectedMetatypes = [.. expectedMetatypes,
                ("8768ec05-4fbb-43ae-b3ba-94ba57610069", "Centaur"),
                ("7a096dc7-b1cb-4df8-b17e-9f28bf8f6d99", "Sasquatch"),
                (pixieId, "Pixie")];
        CollectionAssert.AreEquivalent(expectedMetatypes,
            first.Options.Select(option => (option.OptionId, option.Label)).ToArray());
        foreach (var option in first.Options)
        {
            if (option.OptionId == pixieId)
            {
                // The default Life Modules profile enables SR5 and RF. Pixie's Vanishing power requires HS.
                Assert.IsFalse(option.IsEnabled);
                CollectionAssert.AreEqual(new[] { "life-module-pixie-source-closure-unavailable" }, option.Blockers.ToArray());
            }
            else
            {
                Assert.IsTrue(option.IsEnabled);
                Assert.HasCount(0, option.Blockers);
            }
            if (legacyMetatypes.Any(metatype => metatype.Id == option.OptionId))
                Assert.IsNull(option.BaseBonuses);
        }
        if (usesKarmaBonuses)
        {
            var dwarf = first.Options.Single(option => option.OptionId == "08f2c9cc-f9f8-4f1a-9efb-63555af71788").BaseBonuses;
            var troll = first.Options.Single(option => option.OptionId == "77fa1ed8-f4e6-4763-9f0b-f125318b9782").BaseBonuses;
            Assert.IsNotNull(dwarf);
            Assert.IsNotNull(troll);
            Assert.AreEqual(0, dwarf.Armor);
            Assert.AreEqual(0, dwarf.Reach);
            Assert.AreEqual(20, dwarf.LifestyleCostPercent);
            Assert.AreEqual(1, troll.Armor);
            Assert.AreEqual(1, troll.Reach);
            Assert.AreEqual(100, troll.LifestyleCostPercent);
        }
        Assert.IsTrue(PoisonCompletionProjection(first));
        var second = (CharacterCreationMetatypeCatalogAuthority)ReadCompletionProjection(context, "metatypes");
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(second));
        Assert.IsTrue(PoisonCompletionProjection(second));
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(context, "metatypes")));
    }

    [TestMethod]
    [DataRow("metatypes.xml", true)]
    [DataRow("metatypes.xml", false)]
    [DataRow("settings.xml", true)]
    [DataRow("settings.xml", false)]
    public void Metatype_catalog_cache_rejects_same_length_source_drift_and_ABA(string fileName, bool strongIdentity)
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "priorities.xml", "metatypes.xml", "skills.xml");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), null, strongIdentity);
            string xml = $"<character><settings>{CanonicalLifeModuleSettingsId}</settings></character>";
            var context = resolver.TryCreateContext(xml)!;
            string expected = System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(context, "metatypes"));
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(context, "metatypes")));
            string path = Path.Combine(root, "data", fileName);
            byte[] original = File.ReadAllBytes(path);
            DateTime timestamp = File.GetLastWriteTimeUtc(path);
            byte[] changed = original.ToArray();
            int newline = Array.IndexOf(changed, (byte)'\n');
            Assert.IsGreaterThanOrEqualTo(0, newline);
            changed[newline] = (byte)' ';
            File.WriteAllBytes(path, changed);
            File.SetLastWriteTimeUtc(path, timestamp);
            Assert.IsFalse(context.TryResolveCreationMetatypeCatalog(out var drifted) && drifted.IsAuthoritative);
            File.WriteAllBytes(path, original);
            File.SetLastWriteTimeUtc(path, timestamp);
            Assert.IsFalse(context.TryResolveCreationMetatypeCatalog(out var restored) && restored.IsAuthoritative,
                "An observed drift must remain poisoned even when the original source is restored.");
            var fresh = resolver.TryCreateContext(xml)!;
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(fresh, "metatypes")));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(false, "")]
    [DataRow(true, "")]
    [DataRow(true, "nested/amend_extra_spells.xml")]
    [DataRow(true, "nested/amend_metatypes_notes.xml")]
    [DataRow(true, "nested/amend_table_priorities.xml")]
    public void Metatype_catalog_and_bootstrap_accept_selected_directories_without_metatype_inputs(
        bool amendSettings, string unrelatedFile)
    {
        string root = CreateTempDirectory();
        try
        {
            var ordinary = (CharacterCreationMetatypeCatalogAuthority)ReadCompletionProjection(
                CreateContext(FindCoreRoot(), CharacterXml())!, "metatypes");
            string directory = WriteMetatypeSettingsDirectoryFixture(root, amendSettings);
            if (unrelatedFile.Length != 0)
            {
                string path = Path.Combine(directory, unrelatedFile);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, unrelatedFile == "nested/amend_table_priorities.xml"
                    ? "<chummer><priortysumtotenvalues><A>4</A></priortysumtotenvalues></chummer>"
                    : "<chummer />");
            }
            var document = MetatypeSettingsBootstrapDocument();
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            var context = resolver.TryCreateContext(document.Content)!;
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationSourceProfile(out var profile));
            Assert.IsTrue(context.TryResolveCreationMetatypeCatalog(out var selected));
            Assert.IsTrue(selected.IsAuthoritative, string.Join(",", selected.Blockers));
            Assert.AreEqual(System.Text.Json.JsonSerializer.Serialize(ordinary.Options),
                System.Text.Json.JsonSerializer.Serialize(selected.Options));
            Assert.AreEqual(ordinary.SourceContext.RawMetatypesXmlDigest, selected.SourceContext.RawMetatypesXmlDigest);
            Assert.AreEqual(ordinary.SourceContext.EffectiveMetatypesInputsDigest, selected.SourceContext.EffectiveMetatypesInputsDigest);
            Assert.AreEqual(SettingsId, selected.SourceContext.SettingsProfileId);
            Assert.AreEqual(profile.RawProfileInputsDigest, selected.SourceContext.RawProfileInputsDigest);
            Assert.AreNotEqual(ordinary.SourceContext.RawProfileInputsDigest, selected.SourceContext.RawProfileInputsDigest);
            Assert.AreNotEqual(ordinary.SourceContext.SelectedCustomDataInputsDigest, selected.SourceContext.SelectedCustomDataInputsDigest);
            CollectionAssert.Contains(selected.SourceContext.SourceAnchorIds.ToArray(), "customdata:MetatypePolicy");
            Assert.IsTrue(context.TryResolveCreationAttributePolicy(out var attributes));
            Assert.AreEqual(amendSettings ? 7 : 5, attributes!.KarmaAttribute);
            Assert.IsTrue(CharacterCreationBootstrapAuthority.TryPrepareBinding(
                new CharacterWorkspaceId(Guid.NewGuid().ToString("N")), document, resolver,
                out var binding, out _, out var blockers), string.Join(",", blockers));
            Assert.AreEqual(profile.RawProfileInputsDigest, binding.RawProfileInputsDigest);
            Assert.AreEqual(selected.SourceContext.AuthorityDigest, binding.MetatypeAuthorityDigest);
            Assert.IsNotNull(profile.BootstrapSourceAnchors);
            Assert.AreEqual(profile.RawProfileInputsDigest, profile.BootstrapSourceAnchors.RawProfileInputsDigest);
            Assert.AreEqual(selected.SourceContext.SelectedCustomDataInputsDigest,
                profile.BootstrapSourceAnchors.SelectedCustomDataInputsDigest);
            CollectionAssert.AreEqual(profile.BootstrapSourceAnchors.SourceAnchorIds.ToArray(), binding.SourceAnchorIds.ToArray());
            Assert.IsTrue(CharacterCreationBootstrapBindingDigest.IsValid(binding));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("amend_metatypes.xml")]
    [DataRow("custom_metatypes.xml")]
    [DataRow("override_metatypes.xml")]
    [DataRow("nested/amend_house_metatypes.xml")]
    [DataRow("nested/custom_house_metatypes.xml")]
    [DataRow("nested/OVERRIDE_house_METATYPES.xml")]
    public void Metatype_catalog_and_bootstrap_reject_selected_metatype_custom_inputs(string relativePath)
    {
        string root = CreateTempDirectory();
        try
        {
            string directory = WriteMetatypeSettingsDirectoryFixture(root);
            string path = Path.Combine(directory, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "<chummer><metatypes><metatype><name>Human</name>"
                + "<karma>1</karma></metatype></metatypes></chummer>");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            var document = MetatypeSettingsBootstrapDocument();
            var context = resolver.TryCreateContext(document.Content)!;
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationMetatypeCatalog(out var authority));
            Assert.IsFalse(authority.IsAuthoritative);
            Assert.IsFalse(authority.SourceContext.IsAuthoritative);
            Assert.HasCount(0, authority.Options);
            CollectionAssert.Contains(authority.Blockers.ToArray(), CharacterCreationMetatypeCatalogBlockers.CustomDataUnsupported);
            Assert.IsTrue(CharacterCreationPrerequisiteAuthorityDigest.IsCanonical(authority.SourceContext.SelectedCustomDataInputsDigest));
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var prerequisites));
            Assert.IsFalse(prerequisites.IsAuthoritative);
            CollectionAssert.Contains(prerequisites.Blockers.ToArray(), CharacterCreationPrerequisiteBlockers.MetatypeCustomDataUnsupported);
            Assert.IsFalse(CharacterCreationBootstrapAuthority.TryPrepareBinding(
                new CharacterWorkspaceId(Guid.NewGuid().ToString("N")), document, resolver,
                out _, out _, out var blockers));
            CollectionAssert.Contains(blockers.ToArray(), CharacterCreationBootstrapBlockers.MetatypeAuthorityUnavailable);
            CollectionAssert.Contains(blockers.ToArray(), CharacterCreationMetatypeCatalogBlockers.CustomDataUnsupported);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Metatype_settings_only_cached_authority_rejects_late_custom_data_and_observed_ABA(bool strongIdentity)
    {
        string root = CreateTempDirectory();
        try
        {
            string directory = WriteMetatypeSettingsDirectoryFixture(root);
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), null, strongIdentity);
            string xml = MetatypeSettingsBootstrapDocument().Content;
            var context = resolver.TryCreateContext(xml)!;
            var workspaceId = new CharacterWorkspaceId(Guid.NewGuid().ToString("N"));
            Assert.IsTrue(CharacterCreationBootstrapAuthority.TryPrepareBinding(workspaceId,
                MetatypeSettingsBootstrapDocument(), context, out _, out _, out var baseline), string.Join(",", baseline));
            string expected = System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(context, "metatypes"));
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(context, "metatypes")));
            string path = Path.Combine(directory, "amend_metatypes.xml");
            File.WriteAllText(path, "<chummer><metatypes><metatype><name>Human</name>"
                + "<karma>1</karma></metatype></metatypes></chummer>");
            Assert.IsFalse(context.TryResolveCreationMetatypeCatalog(out var drifted) && drifted.IsAuthoritative);
            Assert.IsFalse(CharacterCreationBootstrapAuthority.TryPrepareBinding(workspaceId,
                MetatypeSettingsBootstrapDocument(), context, out _, out _, out _));
            var fresh = resolver.TryCreateContext(xml)!;
            Assert.IsTrue(fresh.TryResolveCreationMetatypeCatalog(out var unsupported));
            CollectionAssert.Contains(unsupported.Blockers.ToArray(), CharacterCreationMetatypeCatalogBlockers.CustomDataUnsupported);
            File.Delete(path);
            Assert.IsFalse(context.TryResolveCreationMetatypeCatalog(out var restored) && restored.IsAuthoritative);
            Assert.IsFalse(CharacterCreationBootstrapAuthority.TryPrepareBinding(workspaceId,
                MetatypeSettingsBootstrapDocument(), context, out _, out _, out _));
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(
                ReadCompletionProjection(resolver.TryCreateContext(xml)!, "metatypes")));
            Assert.IsTrue(CharacterCreationBootstrapAuthority.TryPrepareBinding(workspaceId,
                MetatypeSettingsBootstrapDocument(), resolver, out _, out _, out var cold), string.Join(",", cold));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Metatype_settings_only_directory_does_not_authorize_metatype_overlays(bool replaceFile)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteMetatypeSettingsDirectoryFixture(root);
            string overlay = Path.Combine(root, "overlay");
            Directory.CreateDirectory(overlay);
            File.WriteAllText(Path.Combine(overlay, replaceFile ? "metatypes.xml" : "metatypes.fragment.xml"),
                replaceFile ? File.ReadAllText(Path.Combine(root, "data", "metatypes.xml")) : "<chummer><metatypes /></chummer>");
            var pack = new ContentOverlayPack("metatype-overlay", "Metatype overlay", overlay, overlay, overlay,
                1, true, replaceFile ? ContentOverlayModes.ReplaceFile : ContentOverlayModes.MergeCatalog, string.Empty);
            var resolver = new FileSystemCharacterSourceDataResolver(new MutableContentOverlayCatalogService(
                Path.Combine(root, "data"), Path.Combine(root, "lang"), [pack]));
            var document = MetatypeSettingsBootstrapDocument();
            var context = resolver.TryCreateContext(document.Content)!;
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationMetatypeCatalog(out var authority));
            Assert.IsFalse(authority.IsAuthoritative);
            CollectionAssert.Contains(authority.Blockers.ToArray(), CharacterCreationMetatypeCatalogBlockers.OverlayUnsupported);
            Assert.IsFalse(CharacterCreationBootstrapAuthority.TryPrepareBinding(
                new CharacterWorkspaceId(Guid.NewGuid().ToString("N")), document, resolver,
                out _, out _, out var blockers));
            CollectionAssert.Contains(blockers.ToArray(), CharacterCreationBootstrapBlockers.MetatypeAuthorityUnavailable);
            CollectionAssert.Contains(blockers.ToArray(), CharacterCreationMetatypeCatalogBlockers.OverlayUnsupported);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("metatypecostskarma", "False", CharacterCreationMetatypeCatalogBlockers.ProfileKarmaModeInvalid)]
    [DataRow("metatypecostskarmamultiplier", "0", CharacterCreationMetatypeCatalogBlockers.ProfileKarmaMultiplierInvalid)]
    [DataRow("mininitiativedice", "-1", CharacterCreationMetatypeCatalogBlockers.ProfileInitiativeFallbackInvalid)]
    [DataRow("dronemods", "invalid", CharacterCreationMetatypeCatalogBlockers.ProfileDroneModsInvalid)]
    public void Metatype_settings_only_directory_preserves_invalid_profile_blockers(string field, string value, string blocker)
    {
        string root = CreateTempDirectory();
        try
        {
            string directory = WriteMetatypeSettingsDirectoryFixture(root);
            File.WriteAllText(Path.Combine(directory, "amend_settings.xml"),
                $"<chummer><settings><setting><id>{SettingsId}</id><{field}>{value}</{field}></setting></settings></chummer>");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            var document = MetatypeSettingsBootstrapDocument();
            var context = resolver.TryCreateContext(document.Content)!;
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationMetatypeCatalog(out var authority));
            Assert.IsFalse(authority.IsAuthoritative);
            CollectionAssert.Contains(authority.Blockers.ToArray(), blocker);
            Assert.IsFalse(authority.Blockers.Contains(CharacterCreationMetatypeCatalogBlockers.CustomDataUnsupported));
            Assert.IsFalse(CharacterCreationBootstrapAuthority.TryPrepareBinding(
                new CharacterWorkspaceId(Guid.NewGuid().ToString("N")), document, resolver,
                out _, out _, out var blockers));
            CollectionAssert.Contains(blockers.ToArray(), CharacterCreationBootstrapBlockers.MetatypeAuthorityUnavailable);
            CollectionAssert.Contains(blockers.ToArray(), blocker);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority, true)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, true)]
    [DataRow(CharacterCreationBuildMethods.Karma, true)]
    [DataRow(CharacterCreationBuildMethods.LifeModules, true)]
    [DataRow(CharacterCreationBuildMethods.Priority, false)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, false)]
    [DataRow(CharacterCreationBuildMethods.Karma, false)]
    [DataRow(CharacterCreationBuildMethods.LifeModules, false)]
    public void Selected_directory_bootstrap_anchors_bind_each_canonical_method(string method, bool selected)
    {
        string root = CreateTempDirectory();
        try
        {
            Assert.IsTrue(CharacterCreationBootstrapProfiles.TryResolveCanonicalSettingsProfileId(method, out string profileId));
            if (selected) WriteMetatypeSettingsDirectoryFixture(root, profileId: profileId);
            else CopyCanonicalDataFiles(root, CharacterCreationBootstrapProfiles.SettingsSourceFile(profileId),
                "priorities.xml", "metatypes.xml", "skills.xml");
            var xml = XDocument.Parse(MetatypeSettingsBootstrapDocument().Content);
            xml.Root!.SetElementValue("settings", profileId);
            xml.Root.SetElementValue("buildmethod", method);
            if (!selected) xml.Root.Element("customdatadirectorynames")!.Remove();
            var document = new WorkspaceDocument(new WorkspacePayloadEnvelope("sr5", 1, "sr5/chum5-xml", xml.ToString()));
            var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
            Assert.IsTrue(CharacterCreationBootstrapAuthority.TryPrepareBinding(
                new CharacterWorkspaceId(Guid.NewGuid().ToString("N")), document, resolver,
                out var binding, out _, out var blockers), string.Join(",", blockers));
            Assert.IsTrue(CharacterCreationBootstrapBindingDigest.IsValid(binding));
            Assert.IsTrue(resolver.TryCreateContext(document.Content)!.TryResolveCreationSourceProfile(out var cold));
            if (selected)
            {
                CollectionAssert.Contains(binding.SourceAnchorIds.ToArray(), "customdata:MetatypePolicy");
                CollectionAssert.AreEqual(binding.SourceAnchorIds.ToArray(), cold.BootstrapSourceAnchors!.SourceAnchorIds.ToArray());
            }
            else
            {
                Assert.IsNull(cold.BootstrapSourceAnchors);
                CollectionAssert.AreEqual(CharacterCreationBootstrapProfiles.ExpectedSourceAnchorIds(method, profileId),
                    binding.SourceAnchorIds.ToArray());
                Assert.IsFalse(System.Text.Json.JsonSerializer.Serialize(cold).Contains("BootstrapSourceAnchors", StringComparison.Ordinal));
            }
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("missing-observation")]
    [DataRow("missing-anchor")]
    [DataRow("unknown-anchor")]
    [DataRow("profile")]
    [DataRow("method")]
    [DataRow("profile-digest")]
    [DataRow("custom-digest")]
    [DataRow("metatype-anchor")]
    [DataRow("prerequisite-anchor")]
    [DataRow("duplicate-metatype-anchor")]
    public void Selected_directory_bootstrap_rejects_inconsistent_typed_anchor_observations(string mutation)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteMetatypeSettingsDirectoryFixture(root);
            var document = MetatypeSettingsBootstrapDocument();
            var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
            var source = resolver.TryCreateContext(document.Content)!;
            Assert.IsTrue(CharacterCreationBootstrapAuthority.TryPrepareBinding(
                new CharacterWorkspaceId(Guid.NewGuid().ToString("N")), document, source, out _, out _, out var baseline),
                string.Join(",", baseline));
            Assert.IsTrue(source.TryResolveCreationSourceProfile(out var profile));
            Assert.IsTrue(source.TryResolveCreationMetatypeCatalog(out var metatypes));
            Assert.IsTrue(source.TryResolveCreationPrerequisiteAuthority(out var prerequisites));
            var observation = profile.BootstrapSourceAnchors!;
            const string custom = "customdata:MetatypePolicy";
            string changedDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(prerequisites with { BuildMethod = "changed" });
            if (mutation == "missing-observation") profile = profile with { BootstrapSourceAnchors = null };
            else if (mutation == "metatype-anchor" || mutation == "duplicate-metatype-anchor")
                metatypes = metatypes with { SourceContext = metatypes.SourceContext with
                {
                    SourceAnchorIds = mutation == "metatype-anchor"
                        ? metatypes.SourceContext.SourceAnchorIds.Where(anchor => anchor != custom).ToArray()
                        : metatypes.SourceContext.SourceAnchorIds.Concat([custom]).ToArray()
                }};
            else if (mutation == "prerequisite-anchor")
            {
                prerequisites = prerequisites with { SourceAnchorIds = prerequisites.SourceAnchorIds.Where(anchor => anchor != custom).ToArray() };
                prerequisites = prerequisites with { AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(prerequisites) };
            }
            else profile = profile with { BootstrapSourceAnchors = mutation switch
            {
                "missing-anchor" => observation with { SourceAnchorIds = observation.SourceAnchorIds.Where(anchor => anchor != custom).ToArray() },
                "unknown-anchor" => observation with { SourceAnchorIds = observation.SourceAnchorIds.Concat(["customdata:Unknown"]).Order(StringComparer.Ordinal).ToArray() },
                "profile" => observation with { SettingsProfileId = CharacterCreationBootstrapProfiles.PrioritySettingsProfileId },
                "method" => observation with { BuildMethod = CharacterCreationBuildMethods.Karma },
                "profile-digest" => observation with { RawProfileInputsDigest = changedDigest },
                "custom-digest" => observation with { SelectedCustomDataInputsDigest = changedDigest },
                _ => throw new InvalidOperationException(mutation)
            }};
            Assert.IsFalse(CharacterCreationBootstrapAuthority.TryPrepareBinding(
                new CharacterWorkspaceId(Guid.NewGuid().ToString("N")), document,
                new BootstrapAnchorContext(profile, metatypes, prerequisites), out _, out _, out var blockers));
            CollectionAssert.Contains(blockers.ToArray(), CharacterCreationBootstrapBlockers.SourceAnchorsInvalid);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("customdata:")]
    [DataRow("customdata:../MetatypePolicy")]
    [DataRow("customdata:MetatypePolicy:../amend_priorities.xml")]
    [DataRow("customdata:MetatypePolicy:/amend_priorities.xml")]
    [DataRow("customdata:MetatypePolicy:nested//amend_priorities.xml")]
    [DataRow("customdata:MetatypePolicy:amend_settings.xml")]
    [DataRow("customdata:MetatypePolicy:amend_metatypes.xml")]
    [DataRow("customdata:Unknown:amend_priorities.xml")]
    [DataRow("unknown:MetatypePolicy")]
    public void Selected_directory_bootstrap_rejects_malformed_or_orphaned_anchor_identities(string invalid)
    {
        string[] anchors = CharacterCreationBootstrapProfiles.ExpectedSourceAnchorIds(CharacterCreationBuildMethods.Priority, SettingsId)
            .Concat(["customdata:MetatypePolicy", invalid]).Order(StringComparer.Ordinal).ToArray();
        Assert.IsFalse(CharacterCreationBootstrapProfiles.HasExactCanonicalSourceAnchors(
            "sr5", CharacterCreationBuildMethods.Priority, SettingsId, anchors));
        string root = CreateTempDirectory();
        try
        {
            WriteMetatypeSettingsDirectoryFixture(root);
            var document = MetatypeSettingsBootstrapDocument();
            var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
            var source = resolver.TryCreateContext(document.Content)!;
            Assert.IsTrue(source.TryResolveCreationSourceProfile(out var profile));
            Assert.IsTrue(source.TryResolveCreationMetatypeCatalog(out var metatypes));
            Assert.IsTrue(source.TryResolveCreationPrerequisiteAuthority(out var prerequisites));
            profile = profile with { BootstrapSourceAnchors = profile.BootstrapSourceAnchors! with { SourceAnchorIds = anchors } };
            metatypes = metatypes with { SourceContext = metatypes.SourceContext with
                { SourceAnchorIds = metatypes.SourceContext.SourceAnchorIds.Concat([invalid]).ToArray() } };
            prerequisites = prerequisites with { SourceAnchorIds = prerequisites.SourceAnchorIds.Concat([invalid]).ToArray() };
            prerequisites = prerequisites with { AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(prerequisites) };
            Assert.IsFalse(CharacterCreationBootstrapAuthority.TryPrepareBinding(
                new CharacterWorkspaceId(Guid.NewGuid().ToString("N")), document,
                new BootstrapAnchorContext(profile, metatypes, prerequisites), out _, out _, out var blockers));
            CollectionAssert.Contains(blockers.ToArray(), CharacterCreationBootstrapBlockers.SourceAnchorsInvalid);
        }
        finally { DeleteTempDirectory(root); }
    }

    private sealed class BootstrapAnchorContext(CharacterCreationSourceProfileAuthority profile,
        CharacterCreationMetatypeCatalogAuthority metatypes, CharacterCreationPrerequisiteAuthority prerequisites)
        : ICharacterSourceDataContext
    {
        public bool TryResolveCreationSourceProfile(out CharacterCreationSourceProfileAuthority authority)
        { authority = profile; return true; }
        public bool TryResolveCreationMetatypeCatalog(out CharacterCreationMetatypeCatalogAuthority authority)
        { authority = metatypes; return true; }
        public bool TryResolveCreationPrerequisiteAuthority(out CharacterCreationPrerequisiteAuthority authority)
        { authority = prerequisites; return true; }
        public bool TryResolveCyberwareGradeDeviceRating(string gradeName, string improvementSource, out int deviceRating)
        { deviceRating = 0; return false; }
        public bool TryResolveVehicleModBonuses(string sourceId, string name, out CharacterVehicleModSourceBonuses bonuses)
        { bonuses = CharacterVehicleModSourceBonuses.Empty; return false; }
    }

    private static string WriteMetatypeSettingsDirectoryFixture(string root, bool amendSettings = true, string profileId = SettingsId)
    {
        string file = CharacterCreationBootstrapProfiles.SettingsSourceFile(profileId);
        CopyCanonicalDataFiles(root, file, "priorities.xml", "metatypes.xml", "skills.xml");
        string path = Path.Combine(root, "data", file);
        var document = XDocument.Load(path);
        var profile = document.Descendants("setting").Single(row => row.Element("id")?.Value == profileId);
        profile.SetElementValue("customdatadirectorynames", string.Empty);
        profile.Element("customdatadirectorynames")!.Add(new XElement("customdatadirectoryname",
            new XElement("directoryname", "MetatypePolicy"), new XElement("order", 0), new XElement("enabled", true)));
        document.Save(path);
        string directory = Path.Combine(root, "customdata", "MetatypePolicy");
        Directory.CreateDirectory(directory);
        if (amendSettings)
            File.WriteAllText(Path.Combine(directory, "amend_" + file),
                $"<chummer><settings><setting><id>{profileId}</id><karmacost><karmaattribute>7</karmaattribute></karmacost></setting></settings></chummer>");
        return directory;
    }

    private static WorkspaceDocument MetatypeSettingsBootstrapDocument() => new(new WorkspacePayloadEnvelope(
        "sr5", 1, "sr5/chum5-xml", CharacterXml($"""
            <buildmethod>Priority</buildmethod><created>False</created><gameedition>SR5</gameedition>
            <customdatadirectorynames><directoryname>MetatypePolicy</directoryname></customdatadirectorynames>
            <{CharacterCreationBootstrapXml.MarkerElement}>
              <{CharacterCreationBootstrapXml.SchemaElement}>{CharacterCreationBootstrapSchemas.MarkerV1}</{CharacterCreationBootstrapXml.SchemaElement}>
              <{CharacterCreationBootstrapXml.StageElement}>{CharacterCreationBootstrapStages.AwaitingFoundationSelection}</{CharacterCreationBootstrapXml.StageElement}>
            </{CharacterCreationBootstrapXml.MarkerElement}>
            """)));

    [TestMethod]
    [DataRow("qualities.xml")]
    [DataRow("spells.xml")]
    [DataRow("traditions.xml")]
    public void Life_talent_cache_alone_rejects_same_length_byte_drift_and_ABA(string fileName)
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings-all-sources.xml", "priorities.xml", "metatypes.xml",
                "skills.xml", "qualities.xml", "spells.xml", "traditions.xml");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), null,
                useStrongChangeIdentity: false);
            string xml = FoundationEffectsCharacterXml.Replace(CanonicalLifeModuleSettingsId,
                "a75e2db7-54b3-4631-9d3a-e6c697a9018a", StringComparison.Ordinal);
            var context = resolver.TryCreateContext(xml);
            Assert.IsNotNull(context);
            var first = (CharacterCreationLifeModuleTalentCatalog)ReadCompletionProjection(context, "life-talents");
            Assert.IsTrue(first.Options.Any(option => option.Restrictions is not null));
            string expected = System.Text.Json.JsonSerializer.Serialize(first);
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(context, "life-talents")));
            string path = Path.Combine(root, "data", fileName);
            byte[] original = File.ReadAllBytes(path);
            DateTime timestamp = File.GetLastWriteTimeUtc(path);
            byte[] changed = original.ToArray();
            int whitespace = Array.IndexOf(changed, (byte)'\n');
            Assert.IsTrue(whitespace >= 0);
            changed[whitespace] = (byte)' ';
            File.WriteAllBytes(path, changed);
            File.SetLastWriteTimeUtc(path, timestamp);
            Assert.IsFalse(context.TryResolveCreationLifeModuleTalents(out var drifted));
            Assert.IsNull(drifted);
            File.WriteAllBytes(path, original);
            File.SetLastWriteTimeUtc(path, timestamp);
            Assert.IsFalse(context.TryResolveCreationLifeModuleTalents(out var restored));
            Assert.IsNull(restored);
            var fresh = resolver.TryCreateContext(xml);
            Assert.IsNotNull(fresh);
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(fresh, "life-talents")));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(SettingsId, "qualities")]
    [DataRow(SettingsId, "magic")]
    [DataRow(SettingsId, "skills")]
    [DataRow(CanonicalSumToTenSettingsId, "qualities")]
    [DataRow(CanonicalSumToTenSettingsId, "magic")]
    [DataRow(CanonicalSumToTenSettingsId, "skills")]
    public void Priority_projection_reuse_preserves_exact_bytes_detaches_lists_and_reduces_allocations(string profile, string kind)
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext($"<character><settings>{profile}</settings>"
            + (kind == "skills" ? "<improvements><improvement><improvementttype>FreeKnowledgeSkills</improvementttype><val>2</val></improvement></improvements>" : string.Empty)
            + "</character>")!;
        long before = GC.GetAllocatedBytesForCurrentThread();
        object first = ReadPriorityProjection(context, kind);
        long coldBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        string expected = System.Text.Json.JsonSerializer.Serialize(first);
        int validations = resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;
        before = GC.GetAllocatedBytesForCurrentThread();
        object second = ReadPriorityProjection(context, kind);
        long warmBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(second));
        Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validations);
        Assert.IsLessThan(coldBytes / 2, warmBytes,
            $"Repeated {kind}: cold={coldBytes:N0}, warm={warmBytes:N0}.");
        Console.WriteLine($"priority-projection {profile} {kind}: cold={coldBytes}; warm={warmBytes}.");

        var firstLists = PriorityProjectionLists(first).ToArray();
        var secondLists = PriorityProjectionLists(second).ToArray();
        Assert.AreEqual(firstLists.Length, secondLists.Length);
        foreach (var (left, right) in firstLists.Zip(secondLists))
        {
            Assert.AreEqual(left.Count, right.Count);
            if (left.Count > 0) Assert.AreNotSame(left, right);
        }
        // Poison every caller-owned list, including nested grant and policy lists.
        // Neither the initial return nor a warm return may expose the snapshot.
        foreach (var list in firstLists.Concat(secondLists))
            if (list.Count > 0 && !list.IsReadOnly) list[0] = list[0] is string ? "caller-poison" : null;
        Assert.AreNotEqual(expected, System.Text.Json.JsonSerializer.Serialize(first));
        Assert.AreNotEqual(expected, System.Text.Json.JsonSerializer.Serialize(second));
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadPriorityProjection(context, kind)));
    }

    [TestMethod]
    [DataRow("qualities", "qualities.xml")]
    [DataRow("qualities", "settings.xml")]
    [DataRow("skills", "settings.xml")]
    [DataRow("skills", "skills.xml")]
    [DataRow("skills", "weapons.xml")]
    [DataRow("magic", "settings.xml")]
    [DataRow("magic", "priorities.xml")]
    [DataRow("magic", "metatypes.xml")]
    [DataRow("magic", "skills.xml")]
    [DataRow("magic", "qualities.xml")]
    [DataRow("magic", "gear.xml")]
    [DataRow("magic", "traditions.xml")]
    [DataRow("magic", "streams.xml")]
    [DataRow("magic", "powers.xml")]
    [DataRow("magic", "spells.xml")]
    [DataRow("magic", "complexforms.xml")]
    public void Priority_projection_cache_rejects_same_length_byte_drift_and_ABA(string kind, string fileName)
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "priorities.xml", "metatypes.xml", "skills.xml", "qualities.xml",
                "gear.xml", "traditions.xml", "streams.xml", "powers.xml", "spells.xml", "complexforms.xml");
            if (kind == "skills") CopyCanonicalDataFiles(root, "weapons.xml");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), null, useStrongChangeIdentity: false);
            var context = resolver.TryCreateContext(CharacterXml())!;
            string expected = System.Text.Json.JsonSerializer.Serialize(ReadPriorityProjection(context, kind));
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadPriorityProjection(context, kind)));
            string path = Path.Combine(root, "data", fileName);
            byte[] original = File.ReadAllBytes(path);
            DateTime timestamp = File.GetLastWriteTimeUtc(path);
            byte[] changed = original.ToArray();
            int newline = Array.IndexOf(changed, (byte)'\n');
            Assert.IsGreaterThanOrEqualTo(0, newline);
            changed[newline] = (byte)' ';
            File.WriteAllBytes(path, changed);
            File.SetLastWriteTimeUtc(path, timestamp);
            Assert.IsFalse(HasPriorityProjection(context, kind), "Identical size/timestamp is not source authority.");
            File.WriteAllBytes(path, original);
            File.SetLastWriteTimeUtc(path, timestamp);
            Assert.IsFalse(HasPriorityProjection(context, kind), "An observed drift poisons this context even after ABA.");
            var fresh = resolver.TryCreateContext(CharacterXml())!;
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadPriorityProjection(fresh, kind)));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("qualities", false)]
    [DataRow("qualities", true)]
    [DataRow("magic", false)]
    [DataRow("magic", true)]
    [DataRow("skills", false)]
    [DataRow("skills", true)]
    public async Task Priority_projection_parallel_readers_remain_detached(string kind, bool warm)
    {
        var context = CreateContext(FindCoreRoot(), CharacterXml())!;
        if (warm) ReadPriorityProjection(context, kind);
        object[] results = await Task.WhenAll(Enumerable.Range(0, 3)
            .Select(_ => Task.Run(() => ReadPriorityProjection(context, kind))));
        string expected = System.Text.Json.JsonSerializer.Serialize(results[0]);
        foreach (var result in results.Skip(1))
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(result));
        foreach (var list in PriorityProjectionLists(results[0]).ToArray())
            if (list.Count > 0 && !list.IsReadOnly) list[0] = list[0] is string ? "caller-poison" : null;
        Assert.AreNotEqual(expected, System.Text.Json.JsonSerializer.Serialize(results[0]));
        foreach (var result in results.Skip(1))
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(result));
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadPriorityProjection(context, kind)));
    }

    private static bool HasPriorityProjection(ICharacterSourceDataContext context, string kind) => kind switch
    {
        "skills" => context.TryResolveCreationSkillsAuthority(out var skills) && skills.IsAuthoritative,
        "qualities" => context.TryResolveCreationQualitiesAuthority(out var qualities) && qualities.IsAuthoritative,
        _ => context.TryResolveCreationMagicResonanceAuthority(out var magic) && magic.IsAuthoritative
    };

    private static object ReadPriorityProjection(ICharacterSourceDataContext context, string kind)
    {
        if (kind == "skills")
        {
            Assert.IsTrue(context.TryResolveCreationSkillsAuthority(out var skills));
            Assert.IsTrue(skills.IsAuthoritative, string.Join(",", skills.Blockers));
            Assert.IsTrue(CharacterCreationSkillsDraftIntegrity.IsValidAuthority(skills));
            Assert.IsNull(skills.TalentAccess);
            return skills;
        }
        if (kind == "qualities")
        {
            Assert.IsTrue(context.TryResolveCreationQualitiesAuthority(out var qualities));
            Assert.IsTrue(qualities.IsAuthoritative, string.Join(",", qualities.Blockers));
            return qualities;
        }
        Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var magic));
        Assert.IsTrue(magic.IsAuthoritative, string.Join(",", magic.Blockers));
        return magic;
    }

    private static IEnumerable<System.Collections.IList> PriorityProjectionLists(object result)
    {
        if (result is CharacterCreationSkillsAuthority skills)
        {
            yield return (System.Collections.IList)skills.ActiveSkills;
            yield return (System.Collections.IList)skills.KnowledgeSkills;
            yield return (System.Collections.IList)skills.SkillGroups;
            yield return (System.Collections.IList)skills.KnowledgePointContributions;
            yield return (System.Collections.IList)skills.SourceAnchorIds;
            yield return (System.Collections.IList)skills.Blockers;
            foreach (var skill in skills.ActiveSkills.Concat(skills.KnowledgeSkills))
            {
                yield return (System.Collections.IList)skill.Specializations;
                yield return (System.Collections.IList)skill.SourceAnchorIds;
            }
            foreach (var group in skills.SkillGroups)
            {
                yield return (System.Collections.IList)group.MemberSkillSourceIds;
                yield return (System.Collections.IList)group.SourceAnchorIds;
            }
            foreach (var contribution in skills.KnowledgePointContributions)
                yield return (System.Collections.IList)contribution.SourceAnchorIds;
            yield break;
        }
        if (result is CharacterCreationQualitiesAuthority qualities)
        {
            yield return (System.Collections.IList)qualities.Options;
            yield return (System.Collections.IList)qualities.GrantedQualities;
            yield return (System.Collections.IList)qualities.SourceAnchorIds;
            yield return (System.Collections.IList)qualities.Blockers;
            foreach (var option in qualities.Options) yield return (System.Collections.IList)option.SourceAnchorIds;
            foreach (var grant in qualities.GrantedQualities) yield return (System.Collections.IList)grant.SourceAnchorIds;
            yield break;
        }
        var magic = (CharacterCreationMagicResonanceAuthority)result;
        yield return (System.Collections.IList)magic.Talents;
        yield return (System.Collections.IList)magic.Metatypes;
        yield return (System.Collections.IList)magic.SourceAnchorIds;
        yield return (System.Collections.IList)magic.Blockers;
        if (magic.MysticAdeptPowerPointPolicy is { } policy)
            yield return (System.Collections.IList)policy.SourceAnchorIds;
        foreach (var metatype in magic.Metatypes) yield return (System.Collections.IList)metatype.SourceAnchorIds;
        foreach (var talent in magic.Talents)
        {
            yield return (System.Collections.IList)talent.RequiredMetatypeNames;
            yield return (System.Collections.IList)talent.RequiredMetatypeCategories;
            yield return (System.Collections.IList)talent.ForbiddenMetatypeNames;
            yield return (System.Collections.IList)talent.SourceAnchorIds;
            yield return (System.Collections.IList)talent.Blockers;
            if (talent.GrantedQualitySources is not { } qualityGrants) continue;
            yield return (System.Collections.IList)qualityGrants;
            foreach (var quality in qualityGrants)
            {
                yield return (System.Collections.IList)quality.SourceAnchorIds;
                if (quality.GrantedGearSources is not { } gearGrants) continue;
                yield return (System.Collections.IList)gearGrants;
                foreach (var gear in gearGrants) yield return (System.Collections.IList)gear.SourceAnchorIds;
            }
        }
        foreach (var catalog in new[] { magic.Traditions, magic.Streams, magic.AdeptPowers, magic.Spells, magic.ComplexForms })
        {
            yield return (System.Collections.IList)catalog;
            foreach (var option in catalog)
            {
                yield return (System.Collections.IList)option.SourceAnchorIds;
                yield return (System.Collections.IList)option.Blockers;
            }
        }
    }

    [TestMethod]
    [DataRow(SettingsId)]
    [DataRow(CanonicalSumToTenSettingsId)]
    public void Ranged_catalog_validates_once_and_isolates_public_loadout_copies(string profile)
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null), null, false);
        using var reads = resolver.CreateValidatedReadScope();
        string xml = $"<character><settings>{profile}</settings></character>";
        using var operation = reads.CreateOperationScope();
        var context = operation.TryCreateContext(xml)!;
        var source = (IRangedLoadoutSource)context;
        var catalog = source.ResolveRangedCatalog();
        Assert.IsNotNull(catalog);
        var detached = ReadRetainedLoadout(context);
        var expected = System.Text.Json.JsonSerializer.Serialize(detached);
        Assert.IsTrue(CharacterCreationLoadoutRules.IsValidAuthority(detached));
        Assert.AreNotSame(detached.Options, catalog.Authority.Options);
        PoisonRetainedLoadout(detached);
        Assert.AreSame(catalog, source.ResolveRangedCatalog());
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(catalog.Authority));
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadRetainedLoadout(context)));
        Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics!.LoadoutProjectionCount);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Immutable_retained_ranged_catalog_preserves_ammunition_bindings_and_refusals(bool warmThroughRetained)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteLoadout6031Fixture(root);
            var live = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), null, false);
            using var liveReads = live.CreateValidatedReadScope();
            string xml = CharacterXml();
            var liveContext = liveReads.TryCreateContext(xml)!;
            var expected = ReadRetainedLoadout(liveContext);
            var liveRanged = (IRangedLoadoutSource)liveContext;
            Assert.IsNotNull(liveRanged.ResolveRangedCatalog());
            Guid ammoId = Guid.Parse("785e7b5d-b7a5-413f-9113-b833f098be97");
            var ammo = new CharacterCareerGearPurchaseSource(ammoId, "Ammo: Regular Ammo", "SR5",
                $"<gear><id>{ammoId}</id><name>Ammo: Regular Ammo</name><category>Ammunition</category>"
                + "<rating>0</rating><source>SR5</source><page>434</page><avail>2R</avail><cost>20</cost>"
                + "<costfor>10</costfor><ammoforweapontype>gun</ammoforweapontype></gear>",
                expected.SourceDigest, expected.ProfileDigest, expected.SourceDigest);
            var expectedAmmo = CharacterCreationLegacySourceProjector.BindCareerAmmunitionSource(ammo, liveContext);
            Assert.IsNotNull(expectedAmmo.Ammunition);
            Assert.IsTrue(liveReads.TryCaptureRuleSources(xml, out var capture));
            Assert.IsNotNull(capture);
            var replay = (FileSystemCharacterSourceDataResolver)capture.CreateReplayResolver();
            using var retainedReads = replay.CreateValidatedReadScope();
            var context = retainedReads.TryCreateContext(xml)!;
            Assert.IsNotNull(context);
            Assert.AreEqual(0, replay.LastSourceInputSnapshotDiagnostics!.LoadoutProjectionCount);
            var ranged = (IRangedLoadoutSource)context;
            CharacterCreationLoadoutAuthority warmed;
            if (warmThroughRetained)
                Assert.IsTrue(((IRetainedCurrentLoadoutSource7956)context)
                    .TryResolveRetainedLoadoutAuthority7956(out warmed));
            else
            {
                var cold = ranged.ResolveRangedCatalog();
                Assert.IsNotNull(cold);
                warmed = cold.Authority;
            }
            string expectedJson = System.Text.Json.JsonSerializer.Serialize(expected);
            Assert.AreEqual(expectedJson, System.Text.Json.JsonSerializer.Serialize(warmed));
            var detached = ReadRetainedLoadout(context);
            Assert.AreNotSame(warmed.Options, detached.Options);
            PoisonRetainedLoadout(detached);
            int cacheHits = replay.LastSourceInputSnapshotDiagnostics!.CacheHitCount;
            var catalog = ranged.ResolveRangedCatalog();
            Assert.IsNotNull(catalog, "A retained-authority warmup must also return the ranged catalog.");
            Assert.AreSame(warmed, catalog.Authority);
            Assert.AreSame(catalog, ranged.ResolveRangedCatalog());
            Assert.AreEqual(expectedJson, System.Text.Json.JsonSerializer.Serialize(catalog.Authority));
            Assert.IsTrue(((System.Collections.IList)catalog.Authority.Options).IsReadOnly);

            var binding = new CharacterCreationLegacySourceProjector.CareerAmmunitionCatalog();
            var first = binding.Bind(ammo, context);
            var second = binding.Bind(ammo, context);
            Assert.IsNotNull(first.Ammunition);
            Assert.IsNotNull(second.Ammunition);
            Assert.AreEqual("Heavy Pistols", first.Ammunition.CategoryWitnesses.Single().Category);
            Assert.AreSame(first.Ammunition.CategoryWitnesses, second.Ammunition.CategoryWitnesses);
            Assert.AreEqual(CharacterCreationLegacySourceProjector.CareerAmmunitionDigest(expectedAmmo),
                CharacterCreationLegacySourceProjector.CareerAmmunitionDigest(first));
            Assert.AreEqual(CharacterCreationLegacySourceProjector.CareerAmmunitionDigest(first),
                CharacterCreationLegacySourceProjector.CareerAmmunitionDigest(second));
            Assert.IsNull(binding.Bind(first with { ProfileDigest = CharacterCreationLoadoutRules.Compute("other") },
                context).Ammunition);
            Assert.IsNull(binding.Bind(first with { SourceXml = first.SourceXml.Replace(">gun<", ">invalid<") },
                context).Ammunition);
            Assert.AreEqual(cacheHits, replay.LastSourceInputSnapshotDiagnostics!.CacheHitCount,
                "Warm immutable ranged reads must not repeat source-input lookups for each ammunition row.");
            Assert.AreEqual(1, replay.LastSourceInputSnapshotDiagnostics.LoadoutProjectionCount);

            File.AppendAllText(Path.Combine(root, "data", "weapons.xml"), "\n");
            Assert.IsNull(liveRanged.ResolveRangedCatalog(), "Live ranged reads must still observe source drift.");
            Assert.IsNull(binding.Bind(first, liveContext).Ammunition,
                "Previously supplied ammunition witnesses cannot survive refused source admission.");
            Assert.AreSame(catalog, ranged.ResolveRangedCatalog(), "The private capture owns its original bytes.");
            Assert.AreEqual(CharacterCreationLegacySourceProjector.CareerAmmunitionDigest(expectedAmmo),
                CharacterCreationLegacySourceProjector.CareerAmmunitionDigest(binding.Bind(ammo, context)));
        }
        finally { DeleteTempDirectory(root); }
    }

    // Retained343 proposal: authored only; execution belongs to the controller.
    [TestMethod]
    [DataRow(SettingsId)]
    [DataRow(CanonicalSumToTenSettingsId)]
    public void Retained_loadout_projection_reuses_detached_catalog_after_fresh_source_admission(string profile)
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null), null, false);
        using var reads = resolver.CreateValidatedReadScope();
        string xml = $"<character><settings>{profile}</settings></character>";
        string expected;
        using (var operation = reads.CreateOperationScope())
        {
            var context = operation.TryCreateContext(xml)!;
            var first = ReadRetainedLoadout(context);
            expected = System.Text.Json.JsonSerializer.Serialize(first);
            Assert.IsTrue(CharacterCreationLoadoutRules.IsValidAuthority(first));
            PoisonRetainedLoadout(first);
            var second = ReadRetainedLoadout(context);
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(second));
            PoisonRetainedLoadout(second);
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadRetainedLoadout(context)));
            Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics!.LoadoutProjectionCount);
        }
        int validations = resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;
        using (var operation = reads.CreateOperationScope())
        {
            var context = operation.TryCreateContext(xml)!;
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadRetainedLoadout(context)));
            Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics!.LoadoutProjectionCount);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validations,
                "A warm projection must still enter through fresh byte admission.");
        }
        using var coldReads = resolver.CreateValidatedReadScope();
        var coldContext = coldReads.TryCreateContext(xml)!;
        Assert.AreEqual(0, resolver.LastSourceInputSnapshotDiagnostics!.LoadoutProjectionCount);
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadRetainedLoadout(coldContext)));
        Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics!.LoadoutProjectionCount,
            "A new request must reconstruct its own catalog.");
    }

    [TestMethod]
    [DataRow("weapons.xml", false)]
    [DataRow("armor.xml", false)]
    [DataRow("settings.xml", false)]
    [DataRow("armor.xml", true)]
    public void Retained_loadout_projection_rejects_same_length_source_drift_and_observed_ABA(
        string fileName, bool strongIdentity)
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "priorities.xml", "metatypes.xml", "skills.xml",
                "weapons.xml", "armor.xml");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), null, strongIdentity);
            using var reads = resolver.CreateValidatedReadScope();
            string xml = $"<character><settings>{SettingsId}</settings></character>";
            var context = reads.TryCreateContext(xml)!;
            string expected = System.Text.Json.JsonSerializer.Serialize(ReadRetainedLoadout(context));
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadRetainedLoadout(context)));
            var ranged = (IRangedLoadoutSource)context;
            Assert.IsNotNull(ranged.ResolveRangedCatalog());
            string path = Path.Combine(root, "data", fileName);
            byte[] original = File.ReadAllBytes(path);
            DateTime timestamp = File.GetLastWriteTimeUtc(path);
            byte[] changed = original.ToArray();
            int newline = Array.IndexOf(changed, (byte)'\n');
            Assert.IsTrue(newline >= 0);
            changed[newline] = (byte)' ';
            File.WriteAllBytes(path, changed);
            File.SetLastWriteTimeUtc(path, timestamp);
            // Ranged admission must observe drift itself, before the public query
            // has a chance to invalidate this held context.
            Assert.IsNull(ranged.ResolveRangedCatalog());
            Assert.IsFalse(context.TryResolveCreationLoadoutAuthority(out _));
            Assert.IsNull(reads.TryCreateContext(xml));
            File.WriteAllBytes(path, original);
            File.SetLastWriteTimeUtc(path, timestamp);
            Assert.IsFalse(context.TryResolveCreationLoadoutAuthority(out _));
            Assert.IsNull(ranged.ResolveRangedCatalog());
            Assert.IsNull(reads.TryCreateContext(xml), "Observed drift cannot revive after A-B-A.");
            using var fresh = resolver.CreateValidatedReadScope();
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadRetainedLoadout(fresh.TryCreateContext(xml)!)));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Retained_loadout_projection_warm_hit_does_not_bypass_operation_exit_source_fence()
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "priorities.xml", "metatypes.xml", "skills.xml",
                "weapons.xml", "armor.xml");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), null, false);
            using var reads = resolver.CreateValidatedReadScope();
            string xml = $"<character><settings>{SettingsId}</settings></character>";
            var operation = reads.CreateOperationScope();
            try
            {
                var context = operation.TryCreateContext(xml)!;
                _ = ReadRetainedLoadout(context);
                _ = ReadRetainedLoadout(context);
                Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics!.LoadoutProjectionCount);
                var ranged = (IRangedLoadoutSource)context;
                var catalog = ranged.ResolveRangedCatalog();
                Assert.IsNotNull(catalog);
                Assert.AreSame(catalog, ranged.ResolveRangedCatalog());
                Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics!.LoadoutProjectionCount);
                // An input first captured by the projection is removed after a warm hit.
                File.Delete(Path.Combine(root, "data", "armor.xml"));
                bool refused = false;
                try { operation.Dispose(); }
                catch (IOException) { refused = true; }
                Assert.IsTrue(refused, "The operation must refuse publication after source drift.");
                Assert.IsNull(reads.TryCreateContext(xml));
            }
            finally { operation.Dispose(); }
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public async Task Retained_loadout_projection_parallel_warm_readers_receive_independent_catalogs()
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null));
        using var reads = resolver.CreateValidatedReadScope();
        var context = reads.TryCreateContext($"<character><settings>{SettingsId}</settings></character>")!;
        string expected = System.Text.Json.JsonSerializer.Serialize(ReadRetainedLoadout(context));
        var calls = Enumerable.Range(0, 3).Select(_ => Task.Run(() => ReadRetainedLoadout(context))).ToArray();
        var results = await Task.WhenAll(calls);
        PoisonRetainedLoadout(results[0]);
        foreach (var result in results.Skip(1))
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(result));
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadRetainedLoadout(context)));
        Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics!.LoadoutProjectionCount);
    }

    [TestMethod]
    [DataRow("weapons.xml", "weapons", CharacterCreationLoadoutKinds.Weapon)]
    [DataRow("armor.xml", "armors", CharacterCreationLoadoutKinds.Armor)]
    public void Loadout6031_final_option_validation_failure_refuses_entire_catalog_without_freezing(
        string fileName, string container, string kind)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteLoadout6031Fixture(root);
            string path = Path.Combine(root, "data", fileName);
            XDocument document = XDocument.Load(path);
            XElement row = new(document.Root!.Element(container)!.Elements(kind).First());
            XElement category = document.Root.Element("categories")!.Elements("category").Single();
            Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryCreateOption(
                kind, row, category, true, 12, out _));
            row.Element("id")!.Value = "ffffffff-ffff-ffff-ffff-ffffffff6031";
            // Preserve the ID/name/category preflight and fixed pricing. This child
            // fails final source-node validation even for an unsupported option.
            row.Add(new XElement(XName.Get("notes", "urn:loadout-6031"), "unsupported"));
            Assert.IsFalse(CharacterCreationLoadoutSourceProjector.TryCreateOption(
                kind, row, category, true, 12, out var invalid));
            Assert.IsNull(invalid);
            document.Root.Element(container)!.Add(row);
            document.Save(path);

            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), null, false);
            using var reads = resolver.CreateValidatedReadScope();
            var context = reads.TryCreateContext(CharacterXml())!;
            Assert.IsNotNull(context);
            AssertLoadout6031CatalogRefused(context, resolver);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("weapons.xml", true)]
    [DataRow("armor.xml", true)]
    [DataRow("weapons.xml", false)]
    [DataRow("armor.xml", false)]
    public void Loadout6031_duplicate_category_refuses_catalog_only_when_referenced(string fileName, bool referenced)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteLoadout6031Fixture(root);
            string path = Path.Combine(root, "data", fileName);
            XDocument document = XDocument.Load(path);
            XElement categories = document.Root!.Element("categories")!;
            XElement duplicate = new(categories.Element("category")!);
            if (!referenced)
            {
                duplicate.Value = "Unused category";
                categories.Add(new XElement(duplicate));
            }
            categories.Add(duplicate);
            document.Save(path);

            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), null, false);
            using var reads = resolver.CreateValidatedReadScope();
            var context = reads.TryCreateContext(CharacterXml())!;
            Assert.IsNotNull(context);
            if (referenced) AssertLoadout6031CatalogRefused(context, resolver);
            else
            {
                var authority = ReadRetainedLoadout(context);
                Assert.IsTrue(CharacterCreationLoadoutRules.IsValidAuthority(authority));
                Assert.HasCount(3, authority.Options);
                Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics!.LoadoutProjectionCount);
            }
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Loadout6031_valid_catalog_preserves_public_option_bytes_and_detaches_returns()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteLoadout6031Fixture(root);
            var expectedOptions = new List<CharacterCreationLoadoutCatalogOption>();
            foreach (var source in new[]
                     {
                         (File: "weapons.xml", Container: "weapons", Kind: CharacterCreationLoadoutKinds.Weapon),
                         (File: "armor.xml", Container: "armors", Kind: CharacterCreationLoadoutKinds.Armor)
                     })
            {
                // The resolver reads through XmlReader without stripping indentation.
                // Keep those text nodes in the source XML and its digest.
                XElement catalog = XDocument.Load(Path.Combine(root, "data", source.File), LoadOptions.PreserveWhitespace).Root!;
                XElement category = catalog.Element("categories")!.Elements("category").Single();
                foreach (XElement row in catalog.Element(source.Container)!.Elements(source.Kind))
                {
                    Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryCreateOption(
                        source.Kind, row, category, true, 12, out var option));
                    Assert.IsNotNull(option);
                    expectedOptions.Add(option);
                }
            }
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), null, false);
            using var reads = resolver.CreateValidatedReadScope();
            var context = reads.TryCreateContext(CharacterXml())!;
            var first = ReadRetainedLoadout(context);
            Assert.IsTrue(CharacterCreationLoadoutRules.IsValidAuthority(first));
            Assert.HasCount(3, first.Options);
            Assert.HasCount(2, first.Options.Where(option => option.IsSelectable).ToArray());
            CollectionAssert.AreEqual(
                System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(expectedOptions.OrderBy(option => option.OptionId, StringComparer.Ordinal).ToArray()),
                System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(first.Options));
            byte[] expected = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(first);
            PoisonRetainedLoadout(first);
            var second = ReadRetainedLoadout(context);
            CollectionAssert.AreEqual(expected, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(second));
            PoisonRetainedLoadout(second);
            CollectionAssert.AreEqual(expected, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(ReadRetainedLoadout(context)));
            Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics!.LoadoutProjectionCount);
        }
        finally { DeleteTempDirectory(root); }
    }

    private static void AssertLoadout6031CatalogRefused(ICharacterSourceDataContext context,
        FileSystemCharacterSourceDataResolver resolver)
    {
        var snapshot = context.GetType().GetField("_creationLoadoutAuthoritySnapshot",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            Assert.IsFalse(context.TryResolveCreationLoadoutAuthority(out var authority));
            Assert.AreSame(CharacterCreationLoadoutAuthority.Unavailable, authority);
            Assert.IsNull(snapshot.GetValue(context), "A refused catalog must never retain a frozen partial authority.");
            Assert.AreEqual(attempt, resolver.LastSourceInputSnapshotDiagnostics!.LoadoutProjectionCount);
            Assert.IsFalse(resolver.LastSourceInputSnapshotDiagnostics.SourceDriftDetected);
        }
    }

    private static void WriteLoadout6031Fixture(string root)
    {
        WriteBaseContent(root, string.Empty,
            "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints><availability>12</availability>"
            + "<multiplyrestrictedcost>False</multiplyrestrictedcost><multiplyforbiddencost>False</multiplyforbiddencost>");
        WritePriorityFixture(root);
        WriteSkillsAuthorityFixture(root);
        XElement weapon = XElement.Parse("""
            <weapon><id>60000000-0000-0000-0000-000000000001</id><name>Fixture Pistol</name>
            <category>Heavy Pistols</category><type>Ranged</type><conceal>0</conceal><accuracy>5</accuracy>
            <reach>0</reach><damage>8P</damage><ap>-1</ap><mode>SA</mode><rc>0</rc><ammo>10(c)</ammo>
            <avail>6R</avail><cost>500</cost><source>SR5</source><page>1</page></weapon>
            """);
        XElement blocked = new(weapon);
        blocked.Element("id")!.Value = "60000000-0000-0000-0000-000000000002";
        blocked.Element("name")!.Value = "Fixture Variable Pistol";
        blocked.Element("cost")!.Value = "Rating * 100";
        blocked.Element("avail")!.Value = "14F";
        new XDocument(new XElement("chummer",
            new XElement("categories", new XElement("category", new XAttribute("type", "gun"), "Heavy Pistols")),
            new XElement("weapons", weapon, blocked))).Save(Path.Combine(root, "data", "weapons.xml"));
        File.WriteAllText(Path.Combine(root, "data", "armor.xml"), """
            <chummer><categories><category>Armor</category></categories><armors><armor>
            <id>70000000-0000-0000-0000-000000000001</id><name>Fixture Armor</name><category>Armor</category>
            <armor>9</armor><armorcapacity>0</armorcapacity><avail>0</avail><cost>1000</cost>
            <source>SR5</source><page>2</page></armor></armors></chummer>
            """);
    }

    private static CharacterCreationLoadoutAuthority ReadRetainedLoadout(ICharacterSourceDataContext context)
    {
        Assert.IsTrue(context.TryResolveCreationLoadoutAuthority(out var authority));
        Assert.IsTrue(authority.IsAuthoritative);
        return authority;
    }

    private static void PoisonRetainedLoadout(CharacterCreationLoadoutAuthority authority)
    {
        static void Poison(IReadOnlyList<string> values)
        {
            if (values is System.Collections.IList { IsReadOnly: false, Count: > 0 } mutable)
                mutable[0] = "caller-poison";
        }
        Poison(authority.SourceAnchorIds);
        Poison(authority.Blockers);
        foreach (var option in authority.Options)
        {
            Poison(option.Blockers);
            Poison(option.SourceAnchorIds);
        }
        ((System.Collections.IList)authority.Options)[0] = authority.Options[0] with { UnitCost = -1m };
    }


    private static object ReadCompletionProjection(ICharacterSourceDataContext context, string kind)
    {
        if (kind == "metatypes")
        {
            Assert.IsTrue(context.TryResolveCreationMetatypeCatalog(out var metatypes));
            Assert.IsTrue(metatypes.IsAuthoritative, string.Join(",", metatypes.Blockers));
            return metatypes;
        }
        if (kind == "life-talents")
        {
            Assert.IsTrue(context.TryResolveCreationLifeModuleTalents(out var talents));
            Assert.IsNotNull(talents);
            return talents;
        }
        if (kind == "skills")
        {
            Assert.IsTrue(context.TryResolveCreationSkillsCatalog(out var catalog));
            Assert.IsNotNull(catalog);
            return catalog;
        }
        if (kind == "gear")
        {
            Assert.IsTrue(context.TryResolveCreationGearAuthority(out var gear));
            Assert.IsTrue(gear.IsAuthoritative);
            return gear;
        }
        if (kind == "lifestyles")
        {
            Assert.IsTrue(context.TryResolveCreationLifestylesAuthority(out var lifestyles));
            Assert.IsTrue(lifestyles.IsAuthoritative, string.Join(",", lifestyles.Blockers));
            return lifestyles;
        }
        if (kind == "life-magic")
        {
            Assert.IsTrue(context.TryResolveCreationLifeModuleMagicCatalog(out var magic));
            Assert.IsNotNull(magic);
            return magic;
        }
        Assert.IsTrue(context.TryResolveCreationLifeModuleQualitiesPolicy(out var policy));
        Assert.IsNotNull(policy);
        return policy;
    }

    [TestMethod]
    [DataRow("skills", false)]
    [DataRow("skills", true)]
    [DataRow("life-quality-policy", false)]
    [DataRow("life-quality-policy", true)]
    [DataRow("life-talents", false)]
    [DataRow("life-talents", true)]
    [DataRow("gear", false)]
    [DataRow("gear", true)]
    [DataRow("life-magic", false)]
    [DataRow("life-magic", true)]
    [DataRow("lifestyles", false)]
    [DataRow("lifestyles", true)]
    [DataRow("metatypes", false)]
    [DataRow("metatypes", true)]
    public async Task Creation_completion_projection_parallel_readers_do_not_share_mutable_results(string kind, bool warm)
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext($"<character><settings>{CanonicalLifeModuleSettingsId}</settings></character>")!;
        if (warm) ReadCompletionProjection(context, kind);
        var calls = Enumerable.Range(0, 3).Select(_ => Task.Run(() => ReadCompletionProjection(context, kind))).ToArray();
        object[] results = await Task.WhenAll(calls);
        string expected = System.Text.Json.JsonSerializer.Serialize(results[0]);
        Assert.IsTrue(results.All(result => System.Text.Json.JsonSerializer.Serialize(result) == expected));
        PoisonCompletionProjection(results[0]);
        foreach (object result in results.Skip(1))
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(result));
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(ReadCompletionProjection(context, kind)));
    }

    private static bool PoisonCompletionProjection(object projection)
    {
        bool changed = false;
        void Poison(IReadOnlyList<string> values)
        {
            if (values is System.Collections.IList { IsReadOnly: false } list && list.Count > 0)
            {
                list[0] = "caller-poison";
                changed = true;
            }
        }
        void ReplaceFirst<T>(IReadOnlyList<T> values, Func<T, T> replace)
        {
            if (values is System.Collections.IList { IsReadOnly: false, Count: > 0 } list)
            {
                list[0] = replace(values[0]);
                changed = true;
            }
        }
        void PoisonTalents(CharacterCreationLifeModuleTalentCatalog talents)
        {
            Poison(talents.SourceAnchorIds);
            foreach (var values in talents.SkillUnlockChoices.Values) Poison(values);
            if (talents.SkillUnlockChoices is System.Collections.IDictionary { IsReadOnly: false } choices)
            {
                choices[talents.SkillUnlockChoices.Keys.First()] = new[] { "caller-poison" };
                changed = true;
            }
            foreach (var row in talents.Options)
            {
                Poison(row.SourceAnchorIds);
                Poison(row.Blockers);
                if (row.Restrictions is { } restrictions)
                {
                    ReplaceFirst(restrictions.SpellCategories, option => option with { Label = "caller-poison" });
                    ReplaceFirst(restrictions.SpiritCategories, option => option with { Label = "caller-poison" });
                }
            }
            ReplaceFirst(talents.Options, row => row with { KarmaCost = -1 });
        }
        if (projection is CharacterCreationMetatypeCatalogAuthority metatypes)
        {
            Poison(metatypes.Blockers);
            Poison(metatypes.SourceContext.EnabledSourcebooks);
            Poison(metatypes.SourceContext.SourceAnchorIds);
            Poison(metatypes.SourceContext.Blockers);
            foreach (var option in metatypes.Options)
            {
                Poison(option.SourceAnchorIds);
                Poison(option.Blockers);
                ReplaceFirst(option.Attributes, attribute => attribute with { Minimum = -999 });
                foreach (var quality in option.GrantedQualities) Poison(quality.SourceAnchorIds);
                ReplaceFirst(option.GrantedQualities, quality => quality with { Name = "caller-poison" });
                foreach (var variant in option.ExcludedMetavariants)
                {
                    Poison(variant.Blockers);
                    Poison(variant.SourceAnchorIds);
                }
                ReplaceFirst(option.ExcludedMetavariants, variant => variant with { Label = "caller-poison" });
            }
            ReplaceFirst(metatypes.Options, option => option with { KarmaCost = -1 });
        }
        else if (projection is CharacterCreationSkillsCatalog catalog)
        {
            Poison(catalog.SourceAnchorIds);
            Poison(catalog.ActiveSkillSourceOrder);
            foreach (var row in catalog.ActiveSkills.Concat(catalog.KnowledgeSkills))
            {
                Poison(row.SourceAnchorIds);
                ReplaceFirst(row.Specializations, option => option with { Name = "caller-poison" });
            }
            foreach (var group in catalog.SkillGroups)
            {
                Poison(group.MemberSkillSourceIds);
                Poison(group.SourceAnchorIds);
            }
            ReplaceFirst(catalog.ActiveSkills, row => row with { Name = "caller-poison" });
            ReplaceFirst(catalog.KnowledgeSkills, row => row with { Name = "caller-poison" });
            ReplaceFirst(catalog.SkillGroups, row => row with { Name = "caller-poison" });
        }
        else if (projection is CharacterCreationGearAuthority gear)
        {
            Poison(gear.Blockers);
            Poison(gear.SourceAnchorIds);
            Poison(gear.Options[0].SourceAnchorIds);
            Poison(gear.Options.First(option => option.Blockers.Count > 0).Blockers);
            if (gear.Options is System.Collections.IList { IsReadOnly: false, Count: > 0 } rows)
            {
                rows[0] = gear.Options[0] with { PackageCost = -1, SourceNodeXml = "caller-poison" };
                changed = true;
            }
        }
        else if (projection is CharacterCreationLifestylesAuthority lifestyles)
        {
            Poison(lifestyles.SourceAnchorIds);
            foreach (var option in lifestyles.LifestyleOptions)
            {
                Poison(option.SourceAnchorIds);
                Poison(option.Blockers);
                foreach (var quality in option.BuiltInQualities) Poison(quality.SourceAnchorIds);
            }
            foreach (var option in lifestyles.QualityOptions)
            {
                Poison(option.SourceAnchorIds);
                Poison(option.Blockers);
                Poison(option.AllowedFreeLifestyleNames);
            }
            if (lifestyles.LifestyleOptions is System.Collections.IList { IsReadOnly: false, Count: > 0 } rows)
            {
                rows[0] = lifestyles.LifestyleOptions[0] with { BaseCost = -1 };
                changed = true;
            }
        }
        else if (projection is CharacterCreationLifeModuleMagicCatalog magic)
        {
            Poison(magic.SourceAnchorIds);
            Poison(magic.Policy.SourceAnchorIds);
            Poison(magic.Policy.PowerPointPolicy.SourceAnchorIds);
            PoisonTalents(magic.Talents);
            foreach (var slice in magic.Catalogs)
            {
                foreach (var row in slice.Options)
                {
                    Poison(row.SourceAnchorIds);
                    Poison(row.Blockers);
                }
                ReplaceFirst(slice.Options, row => row with { CanonicalSourceXml = "caller-poison" });
            }
            ReplaceFirst(magic.Catalogs, row => row with { Kind = "caller-poison" });
        }
        else if (projection is CharacterCreationLifeModuleTalentCatalog talents)
            PoisonTalents(talents);
        else
            Poison(((CharacterCreationKarmaQualitiesPolicy)projection).SourceAnchorIds);
        return changed;
    }

    [TestMethod]
    public void Canonical_active_skill_source_resolves_exact_saved_source_guid()
    {
        string coreRoot = FindCoreRoot();
        ICharacterSourceDataContext context = CreateContext(
            coreRoot,
            $"<character><settings>{SettingsId}</settings></character>")!;

        Assert.IsTrue(context.TryResolveActiveSkillSource(
            "b52f7575-eebf-41c4-938d-df3397b5ee68",
            out CharacterActiveSkillSource source));
        Assert.AreEqual("b52f7575-eebf-41c4-938d-df3397b5ee68", source.SourceSkillId);
        Assert.AreEqual("Aeronautics Mechanic", source.Name);
        Assert.AreEqual("Technical Active", source.SkillCategory);
        Assert.AreEqual("Engineering", source.SkillGroup);
        Assert.AreEqual("LOG", source.DefaultAttribute);
        Assert.IsFalse(source.IsExotic);
        StringAssert.Contains(source.RawSourceXml, "<skillgroup>Engineering</skillgroup>");

        Assert.IsFalse(context.TryResolveActiveSkillSource(
            "11111111-1111-1111-1111-111111111111",
            out _));
    }

    [TestMethod]
    public void Canonical_knowledge_skill_source_resolves_exact_saved_source_guid()
    {
        string coreRoot = FindCoreRoot();
        ICharacterSourceDataContext context = CreateContext(
            coreRoot,
            $"<character><settings>{SettingsId}</settings></character>")!;

        Assert.IsTrue(context.TryResolveKnowledgeSkillSource(
            "9f348c99-27e8-47ac-a098-a8a6a54c446a",
            out CharacterKnowledgeSkillSource source));
        Assert.AreEqual("9f348c99-27e8-47ac-a098-a8a6a54c446a", source.SourceSkillId);
        Assert.AreEqual("Administration", source.Name);
        Assert.AreEqual("Professional", source.SkillCategory);
        Assert.AreEqual("LOG", source.DefaultAttribute);
        StringAssert.Contains(source.RawSourceXml, "<name>Administration</name>");
        Assert.IsNull(
            XElement.Parse(source.RawSourceXml).Element("source"),
            "Canonical source-less knowledge skills are built-in enabled authority.");

        Assert.IsFalse(context.TryResolveKnowledgeSkillSource(
            "11111111-1111-1111-1111-111111111111",
            out _));
        Assert.IsFalse(context.TryResolveKnowledgeSkillSource(
            Guid.Empty.ToString("D"),
            out _));
    }

    [TestMethod]
    public void Quality_level_source_preserves_effective_source_book_and_positive_page()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteQualityCatalog(root, QualityRow("<source>SR5</source><page>123</page>"));
            ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;

            Assert.IsTrue(context.TryResolveQualityLevelSource(
                QualityLevelId,
                "Grounded Quality",
                out CharacterQualityLevelSource source));
            Assert.AreEqual("SR5", source.SourceBook);
            Assert.AreEqual(123, source.SourcePage);
            Assert.AreEqual(
                CharacterCreationQualitiesRules.ComputeSourceNodeDigest(
                    XElement.Parse(QualityRow("<source>SR5</source><page>123</page>"))
                        .ToString(SaveOptions.DisableFormatting)),
                source.SourceNodeDigest);
            Assert.IsTrue(source.SourceCitationResolved);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Character_quality_level_source_preserves_legacy_six_field_shape()
    {
        var source = new CharacterQualityLevelSource("id", "name", "type", 3, false, true)
        {
            SourceBook = "SR5",
            SourcePage = 123,
            SourceNodeDigest = "node"
        };

        var (sourceId, name, qualityType, maximumLevel, noLevels, unsupported) = source;
        Assert.AreEqual("id", sourceId);
        Assert.AreEqual("name", name);
        Assert.AreEqual("type", qualityType);
        Assert.AreEqual(3, maximumLevel);
        Assert.IsFalse(noLevels);
        Assert.IsTrue(unsupported);
    }

    [TestMethod]
    public void Quality_level_source_rejects_disabled_source_book_before_citation_projection()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteQualityCatalog(root, QualityRow("<source>BOOK_NOT_ENABLED</source><page>123</page>"));
            ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;

            Assert.IsFalse(context.TryResolveQualityLevelSource(
                QualityLevelId,
                "Grounded Quality",
                out _));
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Quality_level_source_uses_the_effective_custom_override_citation()
    {
        string root = CreateTempDirectory();
        try
        {
            const string directoryName = "Quality Rules";
            WriteBaseContent(
                root,
                $"<customdatadirectoryname><directoryname>{directoryName}</directoryname>"
                + "<order>0</order><enabled>True</enabled></customdatadirectoryname>");
            WriteQualityCatalog(root, QualityRow("<source>SR5</source><page>123</page>"));
            string customRoot = Path.Combine(root, "customdata", directoryName);
            Directory.CreateDirectory(customRoot);
            File.WriteAllText(
                Path.Combine(customRoot, "manifest.xml"),
                "<manifest><guid>60000000-0000-0000-0000-000000000001</guid>"
                + "<version>1.0.0</version></manifest>");
            File.WriteAllText(
                Path.Combine(customRoot, "override_qualities.xml"),
                $"<chummer><qualities>{QualityRow("<source>SG</source><page>222</page>")}</qualities></chummer>");
            File.WriteAllText(
                Path.Combine(customRoot, "override_z_qualities.xml"),
                $"<chummer><qualities>{QualityRow("<source>SG</source><page>224</page>")}</qualities></chummer>");

            ICharacterSourceDataContext context = CreateContext(
                root,
                CharacterXml($"<customdatadirectorynames><directoryname>{directoryName}</directoryname>"
                             + "</customdatadirectorynames>"))!;

            Assert.IsTrue(context.TryResolveQualityLevelSource(
                QualityLevelId,
                "Grounded Quality",
                out CharacterQualityLevelSource source));
            Assert.AreEqual("SG", source.SourceBook);
            Assert.AreEqual(224, source.SourcePage);
            Assert.AreEqual(
                CharacterCreationQualitiesRules.ComputeSourceNodeDigest(
                    XElement.Parse(QualityRow("<source>SG</source><page>224</page>"))
                        .ToString(SaveOptions.DisableFormatting)),
                source.SourceNodeDigest);
            Assert.AreNotEqual(
                CharacterCreationQualitiesRules.ComputeSourceNodeDigest(
                    XElement.Parse(QualityRow("<source>SR5</source><page>123</page>"))
                        .ToString(SaveOptions.DisableFormatting)),
                source.SourceNodeDigest);
            Assert.IsTrue(source.SourceCitationResolved);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Quality_level_source_marks_conflicting_custom_contributors_unresolved()
    {
        string root = CreateTempDirectory();
        try
        {
            const string directoryName = "Conflicting Quality Rules";
            WriteBaseContent(
                root,
                $"<customdatadirectoryname><directoryname>{directoryName}</directoryname>"
                + "<order>0</order><enabled>True</enabled></customdatadirectoryname>");
            WriteQualityCatalog(root, QualityRow("<source>SR5</source><page>123</page>"));
            string customRoot = Path.Combine(root, "customdata", directoryName);
            Directory.CreateDirectory(customRoot);
            File.WriteAllText(
                Path.Combine(customRoot, "manifest.xml"),
                "<manifest><guid>60000000-0000-0000-0000-000000000002</guid>"
                + "<version>1.0.0</version></manifest>");
            File.WriteAllText(
                Path.Combine(customRoot, "override_qualities.xml"),
                "<chummer><qualities>"
                + QualityRow("<source>SG</source><page>222</page>")
                + QualityRow("<source>SG</source><page>223</page>")
                + "</qualities></chummer>");

            ICharacterSourceDataContext context = CreateContext(
                root,
                CharacterXml($"<customdatadirectorynames><directoryname>{directoryName}</directoryname>"
                             + "</customdatadirectorynames>"))!;

            Assert.IsTrue(context.TryResolveQualityLevelSource(
                QualityLevelId,
                "Grounded Quality",
                out CharacterQualityLevelSource source));
            Assert.AreEqual(string.Empty, source.SourceBook);
            Assert.IsNull(source.SourcePage);
            Assert.AreEqual(string.Empty, source.SourceNodeDigest);
            Assert.IsFalse(source.SourceCitationResolved);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Quality_level_source_marks_duplicate_merge_fragment_rows_unresolved()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteQualityCatalog(root, QualityRow("<source>SR5</source><page>123</page>"));
            string overlayRoot = Path.Combine(root, "overlay");
            string overlayData = Path.Combine(overlayRoot, "data");
            Directory.CreateDirectory(overlayData);
            File.WriteAllText(
                Path.Combine(overlayData, "qualities.fragment.xml"),
                "<chummer><qualities>"
                + QualityRow("<source>SG</source><page>222</page>")
                + QualityRow("<source>SG</source><page>223</page>")
                + "</qualities></chummer>");
            var pack = new ContentOverlayPack(
                "quality-merge",
                "Quality merge",
                overlayRoot,
                overlayData,
                overlayRoot,
                0,
                true,
                ContentOverlayModes.MergeCatalog,
                "");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new MutableContentOverlayCatalogService(
                    Path.Combine(root, "data"), Path.Combine(root, "lang"), [pack]));
            ICharacterSourceDataContext? context = resolver.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);

            Assert.IsTrue(context!.TryResolveQualityLevelSource(
                QualityLevelId,
                "Grounded Quality",
                out CharacterQualityLevelSource source));
            Assert.AreEqual(string.Empty, source.SourceBook);
            Assert.IsNull(source.SourcePage);
            Assert.AreEqual(string.Empty, source.SourceNodeDigest);
            Assert.IsFalse(source.SourceCitationResolved);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    [DataRow("<source>SR5</source>")]
    [DataRow("<source>SR5</source><page>not-a-page</page>")]
    [DataRow("<source>SR5</source><page>0</page>")]
    [DataRow("<source>SR5</source><page>-1</page>")]
    [DataRow("<source>SR5</source><page>2147483648</page>")]
    [DataRow("<source>SR5</source><altpage>456</altpage>")]
    [DataRow("<source>SR5</source><page><value>123</value></page>")]
    [DataRow("<source>SR5</source><page>12</page><page>13</page>")]
    [DataRow("<source>SR5</source><source>SR5</source><page>12</page>")]
    public void Quality_level_source_keeps_legacy_resolution_but_marks_bad_citation_unresolved(
        string citation)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteQualityCatalog(root, QualityRow(citation));
            ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;

            Assert.IsTrue(context.TryResolveQualityLevelSource(
                QualityLevelId,
                "Grounded Quality",
                out CharacterQualityLevelSource source));
            Assert.AreEqual(string.Empty, source.SourceBook);
            Assert.IsNull(source.SourcePage);
            Assert.AreEqual(string.Empty, source.SourceNodeDigest);
            Assert.IsFalse(source.SourceCitationResolved);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Quality_level_source_keeps_legacy_lookup_but_marks_ambiguous_id_citation_unresolved()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteQualityCatalog(
                root,
                QualityRow("<source>SR5</source><page>123</page>")
                + QualityRow("<source>SR5</source><page>124</page>", name: "Conflicting Quality"));
            ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;

            Assert.IsTrue(context.TryResolveQualityLevelSource(
                QualityLevelId,
                "Grounded Quality",
                out CharacterQualityLevelSource source));
            Assert.AreEqual(string.Empty, source.SourceBook);
            Assert.IsNull(source.SourcePage);
            Assert.AreEqual(string.Empty, source.SourceNodeDigest);
            Assert.IsFalse(source.SourceCitationResolved);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Quality_level_source_rejects_duplicate_direct_containers_and_scalar_name_shapes()
    {
        string[] catalogs =
        [
            "<chummer><qualities>"
                + QualityRow("<source>SR5</source><page>123</page>")
                + "</qualities><qualities>"
                + QualityRow("<source>SR5</source><page>124</page>")
                + "</qualities></chummer>",
            "<chummer><qualities>"
                + QualityRow(
                    "<source>SR5</source><page>123</page>",
                    nameMarkup: "<name>Grounded Quality</name><name>Alias</name>")
                + "</qualities></chummer>",
            "<chummer><qualities>"
                + QualityRow(
                    "<source>SR5</source><page>123</page>",
                    nameMarkup: "<name><value>Grounded Quality</value></name>")
                + "</qualities></chummer>"
        ];
        foreach (string catalog in catalogs)
        {
            string root = CreateTempDirectory();
            try
            {
                WriteBaseContent(root, string.Empty);
                File.WriteAllText(Path.Combine(root, "data", "qualities.xml"), catalog);
                ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;

                Assert.IsTrue(context.TryResolveQualityLevelSource(
                    QualityLevelId,
                    "Grounded Quality",
                    out CharacterQualityLevelSource source));
                Assert.AreEqual(string.Empty, source.SourceBook);
                Assert.IsNull(source.SourcePage);
                Assert.AreEqual(string.Empty, source.SourceNodeDigest);
                Assert.IsFalse(source.SourceCitationResolved);
            }
            finally
            {
                DeleteTempDirectory(root);
            }
        }
    }

    [TestMethod]
    public void Quality_level_source_rejects_case_aliases_retained_by_case_sensitive_merge()
    {
        const string lowerId = "50000000-0000-0000-0000-0000000000aa";
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteQualityCatalog(root, QualityRow("<source>SR5</source><page>123</page>", id: lowerId));
            string overlayRoot = Path.Combine(root, "overlay");
            string overlayData = Path.Combine(overlayRoot, "data");
            Directory.CreateDirectory(overlayData);
            File.WriteAllText(
                Path.Combine(overlayData, "qualities.fragment.xml"),
                "<chummer><qualities>"
                + QualityRow("<source>SG</source><page>222</page>", id: lowerId.ToUpperInvariant())
                + "</qualities></chummer>");
            var pack = new ContentOverlayPack(
                "quality-case-merge",
                "Quality case merge",
                overlayRoot,
                overlayData,
                overlayRoot,
                0,
                true,
                ContentOverlayModes.MergeCatalog,
                "");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new MutableContentOverlayCatalogService(
                    Path.Combine(root, "data"), Path.Combine(root, "lang"), [pack]));
            ICharacterSourceDataContext? context = resolver.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);

            Assert.IsTrue(context!.TryResolveQualityLevelSource(
                lowerId,
                "Grounded Quality",
                out CharacterQualityLevelSource source));
            Assert.AreEqual(string.Empty, source.SourceBook);
            Assert.IsNull(source.SourcePage);
            Assert.AreEqual(string.Empty, source.SourceNodeDigest);
            Assert.IsFalse(source.SourceCitationResolved);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Quality_level_source_accepts_single_replace_file_after_ambiguous_base()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteQualityCatalog(
                root,
                QualityRow("<source>SR5</source><page>123</page>")
                + QualityRow("<source>SR5</source><page>124</page>", name: "Conflicting Quality"));
            string overlayRoot = Path.Combine(root, "overlay");
            string overlayData = Path.Combine(overlayRoot, "data");
            Directory.CreateDirectory(overlayData);
            File.WriteAllText(
                Path.Combine(overlayData, "qualities.xml"),
                "<chummer><qualities>"
                + QualityRow("<source>SG</source><page>222</page>")
                + "</qualities></chummer>");
            var pack = new ContentOverlayPack(
                "quality-replace",
                "Quality replace",
                overlayRoot,
                overlayData,
                overlayRoot,
                0,
                true,
                ContentOverlayModes.ReplaceFile,
                "");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new MutableContentOverlayCatalogService(
                    Path.Combine(root, "data"), Path.Combine(root, "lang"), [pack]));
            ICharacterSourceDataContext? context = resolver.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);

            Assert.IsTrue(context!.TryResolveQualityLevelSource(
                QualityLevelId,
                "Grounded Quality",
                out CharacterQualityLevelSource source));
            Assert.AreEqual("SG", source.SourceBook);
            Assert.AreEqual(222, source.SourcePage);
            Assert.IsTrue(source.SourceCitationResolved);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    [DataRow("rewrite")]
    [DataRow("delete")]
    public void Newly_observed_quality_read_drift_poisoning_survives_restore(string mutation)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteQualityCatalog(root, QualityRow("<source>SR5</source><page>123</page>"));
            string path = Path.GetFullPath(Path.Combine(root, "data", "qualities.xml"));
            byte[] original = File.ReadAllBytes(path);
            bool armed = false;
            bool triggered = false;
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), observed =>
                {
                    if (!armed || triggered || observed != path) return;
                    triggered = true;
                    if (mutation == "delete") File.Delete(path);
                    else File.AppendAllText(path, "\n<!-- changed during first read -->");
                }, useStrongChangeIdentity: false);
            using var operation = resolver.CreateOperationScope();
            var context = operation.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);
            armed = true;

            Assert.IsFalse(context.TryResolveQualityLevelSource(QualityLevelId, "Grounded Quality", out _));
            Assert.IsTrue(triggered, "The quality catalog must be first read after context admission.");
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected,
                "A failed first read must poison the snapshot before that file enters its cache.");

            File.WriteAllBytes(path, original);
            Assert.IsNull(operation.TryCreateContext(CharacterXml()),
                "Restoring an uncached file must not revive the same operation.");
            Assert.IsFalse(context.TryResolveQualityLevelSource(QualityLevelId, "Grounded Quality", out _));

            using var freshOperation = resolver.CreateOperationScope();
            var fresh = freshOperation.TryCreateContext(CharacterXml());
            Assert.IsNotNull(fresh);
            Assert.IsTrue(fresh.TryResolveQualityLevelSource(QualityLevelId, "Grounded Quality", out var recovered));
            Assert.IsTrue(recovered.SourceCitationResolved);
            Assert.AreEqual("SR5", recovered.SourceBook);
            Assert.AreEqual(123, recovered.SourcePage);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Quality_level_source_accepts_one_row_per_ordered_global_merge_layer()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteQualityCatalog(root, QualityRow("<source>SR5</source><page>123</page>"));
            string overlayRoot = Path.Combine(root, "overlay");
            string overlayData = Path.Combine(overlayRoot, "data");
            Directory.CreateDirectory(overlayData);
            File.WriteAllText(
                Path.Combine(overlayData, "qualities.a.xml"),
                "<chummer><qualities>"
                + QualityRow("<source>SG</source><page>222</page>")
                + "</qualities></chummer>");
            File.WriteAllText(
                Path.Combine(overlayData, "qualities.b.xml"),
                "<chummer><qualities>"
                + QualityRow("<source>SG</source><page>224</page>")
                + "</qualities></chummer>");
            var pack = new ContentOverlayPack(
                "quality-ordered-merge",
                "Quality ordered merge",
                overlayRoot,
                overlayData,
                overlayRoot,
                0,
                true,
                ContentOverlayModes.MergeCatalog,
                "");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new MutableContentOverlayCatalogService(
                    Path.Combine(root, "data"), Path.Combine(root, "lang"), [pack]));
            ICharacterSourceDataContext? context = resolver.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);

            Assert.IsTrue(context!.TryResolveQualityLevelSource(
                QualityLevelId,
                "Grounded Quality",
                out CharacterQualityLevelSource source));
            Assert.AreEqual("SG", source.SourceBook);
            Assert.AreEqual(224, source.SourcePage);
            Assert.IsTrue(source.SourceCitationResolved);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Quality_level_source_suppresses_citation_after_reentrant_mid_read_drift()
    {
        string root = CreateTempDirectory();
        ICharacterSourceDataResolverOperationScope? operation = null;
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteQualityCatalog(root, QualityRow("<source>SR5</source><page>123</page>"));
            bool armed = false;
            bool triggered = false;
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null),
                path =>
                {
                    if (!armed || triggered
                        || !string.Equals(Path.GetFileName(path), "qualities.xml", StringComparison.Ordinal))
                    {
                        return;
                    }
                    triggered = true;
                    File.AppendAllText(Path.Combine(root, "data", "settings.xml"), " ");
                    Assert.IsNull(operation!.TryCreateContext(CharacterXml()));
                });
            operation = resolver.CreateOperationScope();
            ICharacterSourceDataContext context = operation.TryCreateContext(CharacterXml())!;
            armed = true;

            Assert.IsTrue(context.TryResolveQualityLevelSource(
                QualityLevelId,
                "Grounded Quality",
                out CharacterQualityLevelSource source));
            Assert.IsTrue(triggered);
            Assert.AreEqual(string.Empty, source.SourceBook);
            Assert.IsNull(source.SourcePage);
            Assert.AreEqual(string.Empty, source.SourceNodeDigest);
            Assert.IsFalse(source.SourceCitationResolved);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
        }
        finally
        {
            operation?.Dispose();
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Quality_level_source_rejects_duplicate_or_structured_selected_id_citation()
    {
        string[] idMarkup =
        [
            $"<id>{QualityLevelId}</id><id>{QualityLevelId}</id>",
            $"<id><value>{QualityLevelId}</value></id>"
        ];
        foreach (string selectedId in idMarkup)
        {
            string root = CreateTempDirectory();
            try
            {
                WriteBaseContent(root, string.Empty);
                WriteQualityCatalog(
                    root,
                    QualityRow("<source>SR5</source><page>123</page>", idMarkup: selectedId));
                ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;

                Assert.IsTrue(context.TryResolveQualityLevelSource(
                    QualityLevelId,
                    "Grounded Quality",
                    out CharacterQualityLevelSource source));
                Assert.AreEqual(string.Empty, source.SourceBook);
                Assert.IsNull(source.SourcePage);
                Assert.AreEqual(string.Empty, source.SourceNodeDigest);
                Assert.IsFalse(source.SourceCitationResolved);
            }
            finally
            {
                DeleteTempDirectory(root);
            }
        }
    }

    [TestMethod]
    public void Quality_level_source_rejects_post_context_source_drift()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteQualityCatalog(root, QualityRow("<source>SR5</source><page>123</page>"));
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            ICharacterSourceDataContext context = resolver.TryCreateContext(CharacterXml())!;
            Assert.IsTrue(context.TryResolveQualityLevelSource(
                QualityLevelId,
                "Grounded Quality",
                out CharacterQualityLevelSource initial));
            Assert.AreEqual(QualityLevelId, initial.SourceId);
            string path = Path.Combine(root, "data", "qualities.xml");
            DateTime capturedWriteTime = File.GetLastWriteTimeUtc(path);
            string original = File.ReadAllText(path);
            string tampered = original.Replace("<page>123</page>", "<page>124</page>", StringComparison.Ordinal);
            Assert.AreNotEqual(original, tampered);
            File.WriteAllText(path, tampered);
            File.SetLastWriteTimeUtc(path, capturedWriteTime);

            Assert.IsFalse(context.TryResolveQualityLevelSource(
                QualityLevelId,
                "Grounded Quality",
                out _));
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Creation_skill_projection_matches_individual_specialization_lookup_without_shared_results()
    {
        ICharacterSourceDataContext context = CreateContext(FindCoreRoot(), CharacterXml())!;
        Assert.IsTrue(context.TryResolveCreationSkillsCatalog(out var catalog));
        Assert.IsNotNull(catalog);
        Assert.IsTrue(catalog.ActiveSkills.Any(skill => skill.IsExotic));
        foreach (var skill in catalog.ActiveSkills.Concat(catalog.KnowledgeSkills))
        {
            var kind = skill.Kind == CharacterCreationSkillKinds.Active
                ? CharacterCareerSkillKind.Active : CharacterCareerSkillKind.Knowledge;
            Assert.IsTrue(context.TryResolveCareerSkillSpecializationSource(skill.SourceSkillId, kind, out var single));
            var expected = single.Options.GroupBy(option => option.Name, StringComparer.Ordinal)
                .Select(group => group.OrderBy(option => option.Kind)
                    .ThenBy(option => option.OptionIdentity, StringComparer.Ordinal).First())
                .Select(option => new CharacterCreationSkillSpecializationOption(
                    option.OptionIdentity, option.Name, option.SourceAnchor))
                .OrderBy(option => option.Name, StringComparer.Ordinal)
                .ThenBy(option => option.OptionId, StringComparer.Ordinal).ToArray();
            CollectionAssert.AreEqual(expected, skill.Specializations.ToArray(), skill.Name);
        }
        string digest = catalog.CatalogDigest;
        var first = catalog.ActiveSkills.First(skill => skill.Specializations.Count > 0);
        ((CharacterCreationSkillSpecializationOption[])first.Specializations)[0] =
            new("invented-id", "Caller mutation", "invented-anchor");
        Assert.IsTrue(context.TryResolveCreationSkillsCatalog(out var reloaded));
        Assert.AreEqual(digest, reloaded!.CatalogDigest);
        Assert.IsFalse(reloaded.ActiveSkills.SelectMany(skill => skill.Specializations)
            .Any(option => option.OptionId == "invented-id"));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void Creation_skill_weapon_index_matches_individual_lookup_and_preserves_duplicate_occurrences(
        bool isExotic, bool duplicateWeapon)
    {
        string root = CreateTempDirectory();
        try
        {
            const string skillId = "30000000-0000-0000-0000-000000000003";
            string name = isExotic ? "Exotic Melee Weapon" : "Pistols";
            string weaponCategory = isExotic ? name + "s" : name;
            WriteBaseContent(root, string.Empty);
            // Keep the two Athletics members together. A one-member group
            // invalidates the catalog before weapon selection can be compared.
            WriteSkillsAuthorityFixture(root);
            string skillFile = Path.Combine(root, "data", "skills.xml");
            XDocument skills = XDocument.Load(skillFile);
            skills.Root!.Element("skills")!.Add(XElement.Parse(
                $"<skill><id>{skillId}</id><name>{name}</name><attribute>AGI</attribute>"
                + $"<category>Combat Active</category><default>False</default><skillgroup/><exotic>{isExotic}</exotic>"
                + "<specs><spec> Shared </spec><spec>Other</spec></specs><source>SR5</source></skill>"));
            skills.Save(skillFile);

            static XElement Weapon(string weaponName, string? category = null, string? useSkill = null,
                string? spec = null, string? spec2 = null, string? source = "SR5") => new("weapon",
                new XElement("name", weaponName),
                category is null ? null : new XElement("category", category),
                useSkill is null ? null : new XElement("useskill", useSkill),
                spec is null ? null : new XElement("spec", spec),
                spec2 is null ? null : new XElement("spec2", spec2),
                source is null ? null : new XElement("source", source));

            XElement overlap = Weapon("Overlap & <raw> 日本語", " " + weaponCategory + " ", name, " Shared ", "Other");
            overlap.Add(new XElement("id", "50000000-0000-0000-0000-000000000001"),
                new XComment("Preserve weapon bytes"));
            XElement distinctOccurrence = new(overlap);
            distinctOccurrence.Element("name")!.Value = "Distinct occurrence with same ID";
            var weapons = new XElement("weapons",
                Weapon("Spec2 only", spec2: "Other"),
                Weapon("Wrong case", weaponCategory.ToLowerInvariant(), name.ToLowerInvariant(), "shared", "other"),
                overlap,
                Weapon("Category only", weaponCategory),
                Weapon("Both specs", spec: "Shared", spec2: "Other"),
                Weapon("Disabled", weaponCategory, source: "DISABLED"),
                Weapon(" ", weaponCategory),
                Weapon("Use skill only", useSkill: name),
                Weapon("Spec only", spec: "Shared"),
                Weapon("Other category", isExotic ? name : name + "s"),
                distinctOccurrence,
                Weapon("Absent fields", source: null),
                Weapon("Empty fields", string.Empty, string.Empty, string.Empty, string.Empty),
                Weapon("Absent source", weaponCategory, source: null),
                Weapon("Empty source", weaponCategory, source: string.Empty));
            if (duplicateWeapon) weapons.Add(new XElement(overlap));
            new XDocument(new XElement("chummer", weapons)).Save(Path.Combine(root, "data", "weapons.xml"));

            var context = CreateContext(root, CharacterXml())!;
            Assert.AreEqual(!duplicateWeapon, context.TryResolveCreationSkillsCatalog(out var catalog));
            Assert.AreEqual(!duplicateWeapon, context.TryResolveCareerSkillSpecializationSource(
                skillId, CharacterCareerSkillKind.Active, out var single));
            // Repeated identical rows must still reach duplicate-option refusal;
            // one row matching several index axes must reach the producer once.
            if (duplicateWeapon) return;
            Assert.IsNotNull(catalog);
            string[] expectedWeapons = isExotic
                ? ["Absent source", "Category only", "Distinct occurrence with same ID", "Empty source",
                    "Overlap & <raw> 日本語", "Use skill only"]
                : ["Absent source", "Both specs", "Category only", "Distinct occurrence with same ID", "Empty source",
                    "Overlap & <raw> 日本語", "Spec only", "Spec2 only"];
            CollectionAssert.AreEqual(expectedWeapons, single.Options
                .Where(option => option.Kind == CharacterCareerSkillSpecializationOptionKind.CombatWeapon)
                .Select(option => option.Name).ToArray());
            foreach (var skill in catalog.ActiveSkills.Concat(catalog.KnowledgeSkills))
            {
                var kind = skill.Kind == CharacterCreationSkillKinds.Active
                    ? CharacterCareerSkillKind.Active : CharacterCareerSkillKind.Knowledge;
                Assert.IsTrue(context.TryResolveCareerSkillSpecializationSource(skill.SourceSkillId, kind, out var direct));
                var expected = direct.Options.GroupBy(option => option.Name, StringComparer.Ordinal)
                    .Select(group => group.OrderBy(option => option.Kind)
                        .ThenBy(option => option.OptionIdentity, StringComparer.Ordinal).First())
                    .Select(option => new CharacterCreationSkillSpecializationOption(
                        option.OptionIdentity, option.Name, option.SourceAnchor)).ToArray();
                CollectionAssert.AreEqual(expected, skill.Specializations.ToArray(), skill.Name);
            }
            CollectionAssert.AreEqual(
                new[] { "30000000-0000-0000-0000-000000000001", "30000000-0000-0000-0000-000000000002", skillId },
                catalog.ActiveSkillSourceOrder.ToArray());
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Creation_skill_projection_compares_every_raw_row_across_writer_boundaries()
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic;
        var context = typeof(FileSystemCharacterSourceDataResolver).GetNestedType("SourceDataContext", hidden)!;
        var check = context.GetMethod("ValidSkillCatalogue", hidden | System.Reflection.BindingFlags.Static)!;
        XElement Skill(int suffix, params object[] contents) => new("skill",
            new XElement("id", $"30000000-0000-0000-0000-{suffix:D12}"), new XElement("name", contents));
        var root = new XElement("chummer",
            new XElement("skills",
                Skill(1, new string('x', 20000), new XComment("source"), new XCData("<A & B>")),
                Skill(2, "A & B < C > D 🐉")),
            new XElement("knowledgeskills", Skill(3, new XProcessingInstruction("source", "exact"), "短")));
        var active = root.Element("skills")!.Elements().Reverse().Select(row => new XElement(row)).ToArray();
        var knowledge = new[] { new XElement(root.Element("knowledgeskills")!.Elements().Single()) };
        bool Matches() => (bool)check.Invoke(null, new object[] { root, active, knowledge })!;

        Assert.IsTrue(Matches(), "Source order is immaterial when all raw bytes agree.");
        var comment = active[1].Element("name")!.Nodes().OfType<XComment>().Single();
        comment.Value = "drift!";
        Assert.IsFalse(Matches(), "An equal-length comment edit must invalidate even an unchanged display value.");
        comment.Value = "source";
        Assert.IsTrue(Matches());
        knowledge[0].Element("name")!.Nodes().OfType<XProcessingInstruction>().Single().Data = "other";
        Assert.IsFalse(Matches(), "Compare knowledge rows independently of the preceding active rows.");
    }

    [TestMethod]
    [DataRow("duplicate-active-container")]
    [DataRow("duplicate-knowledge-container")]
    [DataRow("missing-active-container")]
    [DataRow("missing-knowledge-container")]
    [DataRow("container-attribute")]
    [DataRow("container-text")]
    [DataRow("unexpected-row")]
    [DataRow("namespaced-row")]
    [DataRow("duplicate-row")]
    [DataRow("duplicate-cross-kind-id")]
    [DataRow("duplicate-id-field")]
    [DataRow("missing-id")]
    [DataRow("non-d-id")]
    [DataRow("empty-id")]
    [DataRow("nested-id")]
    [DataRow("id-attribute")]
    [DataRow("row-text")]
    [DataRow("row-attribute")]
    [DataRow("namespaced-field")]
    [DataRow("specs-text")]
    [DataRow("unexpected-spec")]
    [DataRow("namespaced-spec")]
    [DataRow("duplicate-spec")]
    [DataRow("duplicate-nested-spec-value")]
    public void Creation_skill_catalogue_validation_rejects_duplicate_and_malformed_inputs(string mutation)
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic;
        var context = typeof(FileSystemCharacterSourceDataResolver).GetNestedType("SourceDataContext", hidden)!;
        var check = context.GetMethod("ValidSkillCatalogue", hidden | System.Reflection.BindingFlags.Static)!;
        var row = new XElement("skill",
            new XElement("id", "a0000000-0000-0000-0000-000000000001"),
            new XElement("specs", new XElement("spec", "Urban"), new XElement("spec", "Wilderness")));
        var knowledgeRow = new XElement("skill", new XElement("id", "b0000000-0000-0000-0000-000000000001"));
        var active = new XElement("skills", row);
        var knowledge = new XElement("knowledgeskills", knowledgeRow);
        var root = new XElement("chummer", active, knowledge);
        // Share row references so refusal must come from validation, not a projected XML mismatch.
        bool Matches() => (bool)check.Invoke(null,
            new object[] { root, active.Elements().ToArray(), knowledge.Elements().ToArray() })!;
        Assert.IsTrue(Matches());

        var id = row.Element("id")!;
        var specs = row.Element("specs")!;
        switch (mutation)
        {
            case "duplicate-active-container": root.Add(new XElement(active)); break;
            case "duplicate-knowledge-container": root.Add(new XElement(knowledge)); break;
            case "missing-active-container": active.Remove(); break;
            case "missing-knowledge-container": knowledge.Remove(); break;
            case "container-attribute": active.SetAttributeValue("extra", "value"); break;
            case "container-text": active.Add(new XText("unexpected")); break;
            case "unexpected-row": row.Name = "other"; break;
            case "namespaced-row": row.Name = XName.Get("skill", "urn:unexpected"); break;
            case "duplicate-row": active.Add(new XElement(row)); break;
            case "duplicate-cross-kind-id": knowledgeRow.Element("id")!.Value = id.Value.ToUpperInvariant(); break;
            case "duplicate-id-field": row.Add(new XElement(id)); break;
            case "missing-id": id.Remove(); break;
            case "non-d-id": id.Value = Guid.Parse(id.Value).ToString("N"); break;
            case "empty-id": id.Value = Guid.Empty.ToString("D"); break;
            case "nested-id": id.ReplaceNodes(new XElement("value", id.Value)); break;
            case "id-attribute": id.SetAttributeValue("extra", "value"); break;
            case "row-text": row.Add(new XText("unexpected")); break;
            case "row-attribute": row.SetAttributeValue("extra", "value"); break;
            case "namespaced-field": row.Add(new XElement(XName.Get("name", "urn:unexpected"), "Name")); break;
            case "specs-text": specs.Add(new XText("unexpected")); break;
            case "unexpected-spec": specs.Add(new XElement("other", "Other")); break;
            case "namespaced-spec": specs.Add(new XElement(XName.Get("spec", "urn:unexpected"), "Other")); break;
            case "duplicate-spec": specs.Add(new XElement("spec", "Urban")); break;
            case "duplicate-nested-spec-value": specs.Add(new XElement("spec", new XElement("name", "Urban"))); break;
            default: Assert.Fail($"Unknown mutation: {mutation}"); break;
        }

        Assert.IsFalse(Matches(), mutation);
    }

    [TestMethod]
    public void Creation_skill_catalogue_validation_preserves_specialization_scope_and_xml_shapes()
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic;
        var context = typeof(FileSystemCharacterSourceDataResolver).GetNestedType("SourceDataContext", hidden)!;
        var check = context.GetMethod("ValidSkillCatalogue", hidden | System.Reflection.BindingFlags.Static)!;
        XElement Skill(int suffix) => new("skill", new XText(" \n"),
            new XElement("specs", new XAttribute("metadata", "kept"), new XText(" \n"),
                new XElement("spec", new XAttribute("metadata", "kept"), "Urban"),
                new XElement("spec", "urban"), new XElement("spec", " Urban"),
                new XElement("spec", new XElement(XName.Get("detail", "urn:detail"), "Wilderness"))),
            new XElement("specs"), new XElement("specs", new XElement("spec", "Urban")),
            new XElement("id", $"a0000000-0000-0000-0000-{suffix:D12}"));
        XNamespace xsi = "http://www.w3.org/2001/XMLSchema-instance";
        var root = new XElement("chummer", new XAttribute(XNamespace.Xmlns + "xsi", xsi.NamespaceName),
            new XAttribute(xsi + "schemaLocation", "http://www.w3.org/2001/XMLSchema skills.xsd"),
            new XText(" \n"), new XElement("skills", Skill(1), Skill(2)),
            new XElement("knowledgeskills", Skill(3)));
        var active = root.Element("skills")!.Elements().ToArray();
        var knowledge = root.Element("knowledgeskills")!.Elements().ToArray();
        bool Matches() => (bool)check.Invoke(null, new object[] { root, active, knowledge })!;

        Assert.IsTrue(Matches(), "Spec values are ordinal and unique only within each specs element.");
        // Keep one shared row while changing only XML markup in the other projected row.
        active[1] = new XElement(active[1]);
        active[1].Element("specs")!.SetAttributeValue("metadata", "drift");
        Assert.IsFalse(Matches(), "Canonical comparison must include attributes even when values agree.");
        active[1].Element("specs")!.SetAttributeValue("metadata", "kept");
        Assert.IsTrue(Matches(), "Each call must validate and compare the current XML again.");
        active[1] = active[0];
        Assert.IsFalse(Matches(), "Repeated projected references cannot replace a distinct raw row.");
    }

    [TestMethod]
    public void Creation_skill_projection_preserves_specialization_xml_bytes_and_writer_boundaries()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteSkillsAuthorityFixture(root);
            CopyCanonicalDataFiles(root, "weapons.xml");
            Assert.IsTrue(CreateContext(root, CharacterXml())!.TryResolveCreationSkillsCatalog(out _),
                "The unmodified fixture must first admit a complete source catalog.");
            string path = Path.Combine(root, "data", "skills.xml");
            XDocument xml = XDocument.Load(path);
            foreach (XElement specs in xml.Descendants("specs"))
            {
                specs.Add(
                    new XElement("spec", "A & B < C > D \"quoted\" 'text' ä 日本語 🐉"),
                    new XElement("spec", "  Trim name, preserve source\r\nsecond\tline  "),
                    new XElement("spec", new XCData("CDATA < & >")),
                    new XElement("spec", "Mixed", new XComment("not the name"),
                        new XProcessingInstruction("source", "exact"), " content"),
                    new XElement("spec", new string('x', 20000)),
                    new XElement("spec", "After large value"));
            }
            xml.Save(path);
            var context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationSkillsCatalog(out var catalog));
            Assert.IsNotNull(catalog);
            foreach (var skill in catalog.ActiveSkills.Concat(catalog.KnowledgeSkills))
            {
                var kind = skill.Kind == CharacterCreationSkillKinds.Active
                    ? CharacterCareerSkillKind.Active : CharacterCareerSkillKind.Knowledge;
                // Career retains its independent per-element ToString path.
                Assert.IsTrue(context.TryResolveCareerSkillSpecializationSource(skill.SourceSkillId, kind, out var legacy));
                var expected = legacy.Options.Select(option => new CharacterCreationSkillSpecializationOption(
                    option.OptionIdentity, option.Name, option.SourceAnchor)).ToArray();
                Assert.HasCount(6, skill.Specializations);
                CollectionAssert.AreEqual(expected, skill.Specializations.ToArray(), skill.Name);
            }
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("skills.xml")]
    [DataRow("weapons.xml")]
    public void Creation_skill_projection_rejects_same_length_source_changes_and_requires_a_fresh_context(string fileName)
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "skills.xml", "weapons.xml", "metatypes.xml", "priorities.xml");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            var context = resolver.TryCreateContext(CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationSkillsCatalog(out var original));
            int validations = resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;
            Assert.IsTrue(context.TryResolveCreationSkillsCatalog(out var unchanged));
            Assert.AreEqual(original!.CatalogDigest, unchanged!.CatalogDigest);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validations);
            RewriteFirstElementValueSameLength(Path.Combine(root, "data", fileName), "name");
            Assert.IsFalse(context.TryResolveCreationSkillsCatalog(out _));
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.SourceDriftDetected);
            var fresh = resolver.TryCreateContext(CharacterXml())!;
            Assert.IsTrue(fresh.TryResolveCreationSkillsCatalog(out var changed));
            Assert.AreNotEqual(original.CatalogDigest, changed!.CatalogDigest);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Creation_skill_projection_rejects_duplicate_identity_even_in_a_disabled_book(bool duplicateFirst)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteSkillsAuthorityFixture(root);
            string path = Path.Combine(root, "data", "skills.xml");
            var xml = XDocument.Load(path);
            var row = xml.Root!.Element("skills")!.Elements("skill").First();
            var duplicate = new XElement(row);
            duplicate.Element("source")!.Value = "DISABLED";
            if (duplicateFirst) row.AddBeforeSelf(duplicate);
            else row.AddAfterSelf(duplicate);
            xml.Save(path);
            var context = CreateContext(root, CharacterXml())!;
            Assert.IsFalse(context.TryResolveCreationSkillsCatalog(out _));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Canonical_creation_skill_catalog_sources_resolve_every_row()
    {
        string coreRoot = FindCoreRoot();
        ICharacterSourceDataContext context = CreateContext(
            coreRoot,
            $"<character><settings>{SettingsId}</settings></character>")!;
        XDocument skills = XDocument.Load(Path.Combine(coreRoot, "Chummer", "data", "skills.xml"));

        string[] unresolvedActive = skills.Root?.Element("skills")?.Elements("skill")
            .Where(row => !context.TryResolveCareerSkillSpecializationSource(
                row.Element("id")?.Value ?? string.Empty,
                CharacterCareerSkillKind.Active,
                out _))
            .Select(row => $"{row.Element("id")?.Value}:{row.Element("name")?.Value}")
            .ToArray() ?? [];
        string[] unresolvedKnowledge = skills.Root?.Element("knowledgeskills")?.Elements("skill")
            .Where(row => !context.TryResolveCareerSkillSpecializationSource(
                row.Element("id")?.Value ?? string.Empty,
                CharacterCareerSkillKind.Knowledge,
                out _))
            .Select(row => $"{row.Element("id")?.Value}:{row.Element("name")?.Value}")
            .ToArray() ?? [];

        Assert.AreEqual(0, unresolvedActive.Length, string.Join(",", unresolvedActive));
        Assert.AreEqual(0, unresolvedKnowledge.Length, string.Join(",", unresolvedKnowledge));
    }

    [TestMethod]
    [DataRow(SettingsId)]
    [DataRow(CharacterCreationBootstrapProfiles.PrioritySettingsProfileId)]
    [DataRow(CharacterCreationBootstrapProfiles.SumToTenSettingsProfileId)]
    [DataRow(CharacterCreationBootstrapProfiles.KarmaSettingsProfileId)]
    [DataRow(CharacterCreationBootstrapProfiles.LifeModulesSettingsProfileId)]
    public void Career_quality_source_and_costs_resolve_the_real_selected_profile(string settingsId)
    {
        string root = FindCoreRoot();
        var context = CreateContext(root, $"<character><settings>{settingsId}</settings></character>")!;
        Assert.IsTrue(context.TryResolveCareerQualitySettings(out var settings, out string rules));
        Assert.AreEqual(new CharacterCareerQualitySettings(1, false, false), settings);
        StringAssert.Contains(rules, settingsId);
        var row = XDocument.Load(Path.Combine(root, "Chummer", "data", "qualities.xml"))
            .Root!.Element("qualities")!.Elements("quality")
            .Single(item => item.Element("name")?.Value == "Ambidextrous");
        Guid sourceId = Guid.Parse(row.Element("id")!.Value);
        Assert.IsTrue(context.TryResolveCareerQualitySource(sourceId, out var source));
        Assert.AreEqual(sourceId, source!.SourceId);
        Assert.AreEqual("Ambidextrous", source.Name);
        Assert.AreEqual("SR5", source.SourceBook);
        Assert.IsTrue(XNode.DeepEquals(row, XElement.Parse(source.RawSourceXml)));
        StringAssert.StartsWith(source.SourceInputsDigest, "sha256:");
        StringAssert.StartsWith(source.ProfileInputsDigest, "sha256:");
        Assert.IsFalse(context.TryResolveCareerQualitySource(Guid.Empty, out _));
        Assert.IsFalse(context.TryResolveCareerQualitySource(Guid.NewGuid(), out _),
            "An unrelated saved instance ID must not fall back to a matching display name.");
        Assert.IsTrue(context.TryResolveCareerQualityCatalog(out var catalog));
        Assert.AreEqual(source, catalog.Single(item => item.SourceId == sourceId));
        Assert.AreEqual(catalog.Count, catalog.Select(item => item.SourceId).Distinct().Count());
        Assert.IsTrue(catalog.Count > 10, "The real profile must offer a catalog, not a hand-picked fixture.");
    }

    [TestMethod]
    [DataRow("1", "False", "False", true)]
    [DataRow("3", "True", "True", true)]
    [DataRow("0", "True", "False", true)]
    [DataRow("-1", "False", "False", false)]
    [DataRow("2147483647", "False", "False", false)]
    [DataRow("1", "", "False", false)]
    [DataRow("1", " True ", "False", false)]
    [DataRow("1", "False", "1", false)]
    [DataRow("<value>1</value>", "False", "False", false)]
    public void Career_quality_settings_require_exact_profile_values(string karma, string purchases, string refunds, bool valid)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteCareerQualitySettings(root, karma, purchases, refunds);
            var context = CreateContext(root, CharacterXml())!;
            Assert.AreEqual(valid, context.TryResolveCareerQualitySettings(out var settings, out string raw));
            if (valid)
            {
                Assert.AreEqual(int.Parse(karma, System.Globalization.CultureInfo.InvariantCulture), settings.KarmaQuality);
                Assert.AreEqual(bool.Parse(purchases), settings.DontDoubleQualityPurchases);
                Assert.AreEqual(bool.Parse(refunds), settings.DontDoubleQualityRefunds);
                Assert.IsFalse(string.IsNullOrEmpty(raw));
            }
            else Assert.AreEqual(string.Empty, raw);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("missing-settings")]
    [DataRow("duplicate-settings")]
    [DataRow("duplicate-quality")]
    [DataRow("duplicate-id")]
    [DataRow("duplicate-name")]
    [DataRow("namespace-name")]
    [DataRow("disabled-book")]
    [DataRow("structured-name")]
    public void Career_quality_authority_rejects_missing_ambiguous_or_disabled_inputs(string scenario)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            if (scenario != "missing-settings") WriteCareerQualitySettings(root, "1", "False", "False");
            var row = XElement.Parse(QualityRow("<source>SR5</source><karma>4</karma><bonus><ambidextrous/></bonus>"));
            if (scenario == "duplicate-id") row.Add(new XElement("id", QualityLevelId));
            if (scenario == "duplicate-name") row.Add(new XElement("name", "Ambiguous"));
            if (scenario == "namespace-name") row.Add(new XElement(XName.Get("name", "urn:quality-test"), "Ambiguous"));
            if (scenario == "structured-name") row.Element("name")!.Add(new XElement("value", "Nested"));
            if (scenario == "disabled-book") row.Element("source")!.Value = "DISABLED";
            WriteQualityCatalog(root, row.ToString(SaveOptions.DisableFormatting)
                + (scenario == "duplicate-quality" ? row.ToString(SaveOptions.DisableFormatting) : string.Empty));
            if (scenario == "duplicate-settings")
            {
                string path = Path.Combine(root, "data", "settings.xml");
                var document = XDocument.Load(path);
                var profile = document.Root!.Element("settings")!.Element("setting")!;
                profile.AddAfterSelf(new XElement(profile));
                document.Save(path);
            }
            var context = CreateContext(root, CharacterXml());
            if (context is null) return; // A context-level rejection also fails closed.
            if (scenario.EndsWith("settings", StringComparison.Ordinal))
                Assert.IsFalse(context.TryResolveCareerQualitySettings(out _, out _));
            else
                Assert.IsFalse(context.TryResolveCareerQualitySource(Guid.Parse(QualityLevelId), out _), scenario);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Career_quality_retained_context_rejects_source_and_profile_drift_without_revival()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteCareerQualitySettings(root, "1", "False", "False");
            string quality = QualityRow("<source>SR5</source><karma>4</karma><bonus><ambidextrous/></bonus>");
            WriteQualityCatalog(root, quality);
            Guid id = Guid.Parse(QualityLevelId);
            var original = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(original.TryResolveCareerQualitySource(id, out var oldSource));
            Assert.IsTrue(original.TryResolveCareerQualitySettings(out _, out string oldRules));
            WriteQualityCatalog(root, quality.Replace("<karma>4", "<karma>5", StringComparison.Ordinal));
            Assert.IsFalse(original.TryResolveCareerQualitySource(id, out _));
            var fresh = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(fresh.TryResolveCareerQualitySource(id, out var changedSource));
            Assert.AreNotEqual(oldSource!.SourceInputsDigest, changedSource!.SourceInputsDigest);
            WriteQualityCatalog(root, quality);
            Assert.IsFalse(original.TryResolveCareerQualitySource(id, out _), "Observed source drift must remain rejected after A-B-A.");
            var profileContext = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(profileContext.TryResolveCareerQualitySettings(out _, out _));
            string settingsPath = Path.Combine(root, "data", "settings.xml");
            string before = File.ReadAllText(settingsPath);
            File.WriteAllText(settingsPath, before.Replace("#,0.###", "#,0.##", StringComparison.Ordinal));
            Assert.IsFalse(profileContext.TryResolveCareerQualitySettings(out _, out _));
            Assert.IsFalse(profileContext.TryResolveCareerQualitySource(id, out _));
            var newProfileContext = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(newProfileContext.TryResolveCareerQualitySettings(out _, out string newRules));
            Assert.AreNotEqual(oldRules, newRules, "Raw profile changes bind even when the quality price is identical.");
            File.WriteAllText(settingsPath, before);
            Assert.IsFalse(profileContext.TryResolveCareerQualitySettings(out _, out _));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(ContentOverlayModes.ReplaceFile)]
    [DataRow(ContentOverlayModes.MergeCatalog)]
    public void Career_quality_source_preserves_exact_overlay_effects_and_digest(string mode)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteCareerQualitySettings(root, "1", "False", "False");
            WriteQualityCatalog(root, QualityRow("<source>SR5</source><karma>4</karma><bonus><ambidextrous/></bonus>"));
            Guid id = Guid.Parse(QualityLevelId);
            Assert.IsTrue(CreateContext(root, CharacterXml())!.TryResolveCareerQualitySource(id, out var baseline));
            string overlayData = Path.Combine(root, "overlay", "data");
            Directory.CreateDirectory(overlayData);
            var row = XElement.Parse(QualityRow("<source>SR5</source><karma>7</karma><bonus><unknown-effect/></bonus>"));
            File.WriteAllText(Path.Combine(overlayData, "qualities.xml"), $"<chummer><qualities>{row}</qualities></chummer>");
            var resolver = new FileSystemCharacterSourceDataResolver(new MutableContentOverlayCatalogService(
                Path.Combine(root, "data"), Path.Combine(root, "lang"),
                [new("quality-test", "Quality test", Path.Combine(root, "overlay"), overlayData,
                    Path.Combine(root, "overlay", "lang"), 1, true, mode, string.Empty)]));
            var context = resolver.TryCreateContext(CharacterXml())!;
            Assert.IsTrue(context.TryResolveCareerQualitySource(id, out var source));
            Assert.IsTrue(XNode.DeepEquals(row, XElement.Parse(source!.RawSourceXml)),
                "Even an unsupported effect must reach the rule projector intact; source lookup grants no mutation authority.");
            Assert.AreNotEqual(baseline!.SourceInputsDigest, source.SourceInputsDigest);
            Assert.IsTrue(context.TryResolveCareerQualityCatalog(out var catalog));
            Assert.AreEqual(source, catalog.Single(item => item.SourceId == id));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Career_quality_selected_custom_amendments_are_ordered_and_bound()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root,
                "<customdatadirectoryname><directoryname>Quality Rules</directoryname><order>0</order><enabled>True</enabled></customdatadirectoryname>");
            WriteCareerQualitySettings(root, "1", "False", "False");
            WriteQualityCatalog(root, QualityRow("<source>SR5</source><karma>4</karma><bonus><ambidextrous/></bonus>"));
            string directory = Path.Combine(root, "customdata", "Quality Rules");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "amend_qualities.xml");
            File.WriteAllText(path, $"<chummer><qualities><quality><id>{QualityLevelId}</id><karma>7</karma></quality></qualities></chummer>");
            string character = CharacterXml("<customdatadirectorynames><directoryname>Quality Rules</directoryname></customdatadirectorynames>");
            var context = CreateContext(root, character)!;
            Assert.IsTrue(context.TryResolveCareerQualitySource(Guid.Parse(QualityLevelId), out var first));
            Assert.AreEqual("7", XElement.Parse(first!.RawSourceXml).Element("karma")!.Value);
            Assert.IsTrue(context.TryResolveCareerQualityCatalog(out var catalog));
            Assert.AreEqual(first, catalog.Single(item => item.SourceId == first.SourceId));
            File.WriteAllText(path, File.ReadAllText(path).Replace("<karma>7", "<karma>8", StringComparison.Ordinal));
            Assert.IsFalse(context.TryResolveCareerQualitySource(Guid.Parse(QualityLevelId), out _));
            var fresh = CreateContext(root, character)!;
            Assert.IsTrue(fresh.TryResolveCareerQualitySource(Guid.Parse(QualityLevelId), out var second));
            Assert.AreEqual("8", XElement.Parse(second!.RawSourceXml).Element("karma")!.Value);
            Assert.AreNotEqual(first.CustomDataInputsDigest, second.CustomDataInputsDigest);
            Assert.IsFalse(context.TryResolveCareerQualityCatalog(out _));
            Assert.IsTrue(fresh.TryResolveCareerQualityCatalog(out var freshCatalog));
            Assert.AreEqual(second, freshCatalog.Single(item => item.SourceId == second.SourceId));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("duplicate-quality")]
    [DataRow("duplicate-container")]
    [DataRow("namespaced-container")]
    [DataRow("namespaced-row")]
    [DataRow("unknown-row")]
    [DataRow("empty-id")]
    [DataRow("malformed-id")]
    [DataRow("duplicate-id-field")]
    [DataRow("structured-name")]
    [DataRow("too-many")]
    public void Career_quality_catalog_rejects_ambiguous_or_malformed_inventory(string scenario)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteQualityCatalog(root, QualityRow("<source>SR5</source><karma>4</karma>"));
            string path = Path.Combine(root, "data", "qualities.xml");
            var document = XDocument.Load(path);
            var container = document.Root!.Element("qualities")!;
            var row = container.Element("quality")!;
            switch (scenario)
            {
                case "duplicate-quality": container.Add(new XElement(row)); break;
                case "duplicate-container": document.Root.Add(new XElement(container)); break;
                case "namespaced-container": document.Root.Add(new XElement(XName.Get("qualities", "urn:test"))); break;
                case "namespaced-row": row.Name = XName.Get("quality", "urn:test"); break;
                case "unknown-row": container.Add(new XElement("not-a-quality")); break;
                case "empty-id": row.Element("id")!.Value = Guid.Empty.ToString("D"); break;
                case "malformed-id": row.Element("id")!.Value = "not-a-guid"; break;
                case "duplicate-id-field": row.Add(new XElement(row.Element("id")!)); break;
                case "structured-name": row.Element("name")!.Add(new XElement("value", "Nested")); break;
                case "too-many":
                    for (int i = 0; i < 4096; i++)
                    {
                        var extra = new XElement(row);
                        extra.Element("id")!.Value = Guid.NewGuid().ToString("D");
                        container.Add(extra);
                    }
                    break;
            }
            document.Save(path);
            var context = CreateContext(root, CharacterXml());
            Assert.IsNotNull(context);
            Assert.IsFalse(context.TryResolveCareerQualityCatalog(out var catalog), scenario);
            Assert.HasCount(0, catalog, "A failed read must not leak a partial selectable list.");
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Career_quality_catalog_filters_disabled_books_and_keeps_snapshots_detached_and_drift_bound()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            string enabled = QualityRow("<source>SR5</source><karma>4</karma>");
            var disabled = XElement.Parse(enabled);
            disabled.Element("id")!.Value = Guid.NewGuid().ToString("D");
            disabled.Element("source")!.Value = "DISABLED";
            WriteQualityCatalog(root, enabled + disabled.ToString(SaveOptions.DisableFormatting));
            string path = Path.Combine(root, "data", "qualities.xml");
            string before = File.ReadAllText(path);
            var context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCareerQualityCatalog(out var catalog));
            Assert.HasCount(1, catalog);
            Assert.AreEqual(Guid.Parse(QualityLevelId), catalog[0].SourceId);
            Assert.IsTrue(context.TryResolveCareerQualityCatalog(out var again));
            Assert.AreNotSame(catalog, again);
            CollectionAssert.AreEqual(catalog.ToArray(), again.ToArray());
            Assert.ThrowsExactly<NotSupportedException>(() =>
                ((IList<CharacterCareerQualitySource>)catalog)[0] = catalog[0] with { Name = "Modified" });
            File.WriteAllText(path, before.Replace("<karma>4", "<karma>5", StringComparison.Ordinal));
            Assert.IsFalse(context.TryResolveCareerQualityCatalog(out _));
            File.WriteAllText(path, before);
            Assert.IsFalse(context.TryResolveCareerQualityCatalog(out _), "An observed A-B-A must not revive the snapshot.");
            Assert.IsTrue(CreateContext(root, CharacterXml())!.TryResolveCareerQualityCatalog(out var fresh));
            CollectionAssert.AreEqual(catalog.ToArray(), fresh.ToArray());
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Career_quality_metatype_authority_retains_actual_restrictions_and_observed_drift()
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "metatypes.xml");
            string character = $"<character><settings>{SettingsId}</settings>"
                + "<metatype>Human</metatype><metatypeguid>a53d885d-a4a4-443d-b6a6-b0a55b0a96c7</metatypeguid></character>";
            string path = Path.Combine(root, "data", "metatypes.xml");
            string before = File.ReadAllText(path);
            byte[] beforeBytes = File.ReadAllBytes(path);
            var context = CreateContext(root, character)!;
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCareerQualityMetatype(out var original, out var originalAuthority));
            var document = XDocument.Parse(before);
            document.Root!.Element("metatypes")!.Elements("metatype")
                .Single(row => row.Element("name")!.Value == "Human")
                .Add(XElement.Parse("<qualityrestriction><positive><quality>Erased</quality></positive></qualityrestriction>"));
            File.WriteAllText(path, document.ToString());
            Assert.IsFalse(context.TryResolveCareerQualityMetatype(out _, out _));
            var fresh = CreateContext(root, character)!;
            Assert.IsTrue(fresh.TryResolveCareerQualityMetatype(out var changed, out var changedAuthority));
            Assert.AreNotEqual(originalAuthority, changedAuthority);
            StringAssert.Contains(changed, "<quality>Erased</quality>");
            File.WriteAllBytes(path, beforeBytes);
            Assert.IsFalse(context.TryResolveCareerQualityMetatype(out _, out _), "Observed A-B-A stays invalid.");
            Assert.IsTrue(CreateContext(root, character)!.TryResolveCareerQualityMetatype(out var restored, out var restoredAuthority));
            Assert.AreEqual(original, restored);
            Assert.AreEqual(originalAuthority, restoredAuthority);
        }
        finally { DeleteTempDirectory(root); }
    }

    private static void WriteCareerQualitySettings(string root, string karma, string purchases, string refunds)
    {
        string path = Path.Combine(root, "data", "settings.xml");
        File.WriteAllText(path, File.ReadAllText(path)
            .Replace("</karmacost>", $"<karmaquality>{karma}</karmaquality></karmacost>", StringComparison.Ordinal)
            .Replace("</setting>", $"<dontdoublequalities>{purchases}</dontdoublequalities>"
                + $"<dontdoublequalityrefunds>{refunds}</dontdoublequalityrefunds></setting>", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Canonical_career_reputation_policy_is_profile_bound()
    {
        ICharacterSourceDataContext context = CreateContext(FindCoreRoot(),
            $"<character><settings>{SettingsId}</settings></character>")!;
        Assert.IsTrue(context.TryResolveCareerReputationSettings(out var settings, out string rawRuleState));
        Assert.IsFalse(settings.UseCalculatedPublicAwareness);
        StringAssert.Contains(rawRuleState, SettingsId);
        Assert.IsFalse(string.IsNullOrWhiteSpace(rawRuleState));
    }

    [TestMethod]
    public void Career_reputation_reads_real_profile_and_saved_document_without_defaulting_missing_policy()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            string path = Path.Combine(root, "data", "settings.xml");
            string profile = File.ReadAllText(path);
            File.WriteAllText(path, profile.Replace("</setting>",
                "<usecalculatedpublicawareness>True</usecalculatedpublicawareness></setting>", StringComparison.Ordinal));
            var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
            var saved = new WorkspaceStoredDocument(new CharacterWorkspaceId("real-reputation-profile"),
                new WorkspaceDocument(CharacterXml("""
                    <created>True</created><streetcred>1</streetcred><notoriety>2</notoriety>
                    <publicawareness>1</publicawareness><burntstreetcred>0</burntstreetcred>
                    <expenses><expense><type>Karma</type><amount>30</amount><refund>False</refund></expense></expenses>
                    <improvements/>
                    """), "sr5"), 7, 7, DateTimeOffset.UnixEpoch);
            string storePath = Path.Combine(root, "workspaces");
            var store = new FileWorkspaceStore(storePath);
            Assert.IsTrue(store.CreateWorkspaceDocument(saved.Id, saved.Document).Success);
            Assert.IsTrue(store.SaveCheckpoint(saved.Id, 1).Success);
            saved = new FileWorkspaceStore(storePath).Get(saved.Id).Value!;
            var beforeFiles = Directory.GetFiles(storePath, "*", SearchOption.AllDirectories)
                .ToDictionary(file => file, File.ReadAllBytes, StringComparer.Ordinal);
            Assert.IsTrue(CharacterCareerReputationProjector.TryRead(saved, resolver, out var calculated, out var error), error);
            Assert.AreEqual(30, calculated!.Reputation.Inputs.CareerKarma);
            Assert.AreEqual(3, calculated.Reputation.TotalPublicAwareness);
            File.WriteAllText(path, profile.Replace("</setting>",
                "<usecalculatedpublicawareness>False</usecalculatedpublicawareness></setting>", StringComparison.Ordinal));
            Assert.IsTrue(CharacterCareerReputationProjector.TryRead(saved, resolver, out var manual, out error), error);
            Assert.AreEqual(1, manual!.Reputation.TotalPublicAwareness);
            Assert.AreNotEqual(calculated.RuleStateDigest, manual.RuleStateDigest);
            Assert.AreEqual(calculated.SourceDigest, manual.SourceDigest);
            File.WriteAllText(path, profile);
            Assert.IsFalse(CharacterCareerReputationProjector.TryRead(saved, resolver, out var unavailable, out error));
            Assert.IsNull(unavailable);
            Assert.AreEqual("reputation_source_unavailable", error);
            foreach (var file in beforeFiles)
                CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(file.Key), "Projection must not rewrite the saved workspace.");
            Assert.AreEqual(beforeFiles.Count, Directory.GetFiles(storePath, "*", SearchOption.AllDirectories).Length);
            Assert.AreEqual(1L, new FileWorkspaceStore(storePath).Get(saved.Id).Value!.ContentRevision);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Saved_after_run_reward_flows_into_reputation_and_burn_preview_without_recredit_or_mutation()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            string profilePath = Path.Combine(root, "data", "settings.xml");
            File.WriteAllText(profilePath, File.ReadAllText(profilePath).Replace("</setting>",
                "<usecalculatedpublicawareness>True</usecalculatedpublicawareness></setting>", StringComparison.Ordinal));
            string storePath = Path.Combine(root, "reward-workspaces");
            var store = new FileWorkspaceStore(storePath);
            var id = new CharacterWorkspaceId("reputation-after-reward");
            var document = new WorkspaceDocument(CharacterXml("""
                <created>True</created><karma>100</karma><nuyen>1000</nuyen>
                <streetcred>1</streetcred><notoriety>2</notoriety><publicawareness>1</publicawareness>
                <burntstreetcred>0</burntstreetcred><expenses/><improvements/><notes>Preserve runner</notes>
                """), "sr5");
            Assert.IsTrue(store.CreateWorkspaceDocument(id, document).Success);
            Assert.IsTrue(store.SaveCheckpoint(id, 1).Success);
            var rewards = new WorkspaceCharacterAfterRunRewardService(store);
            var preview = rewards.Preview(new CharacterAfterRunRewardPreviewRequest(id, Guid.NewGuid(), Guid.NewGuid(),
                30, 12500, new DateTime(2078, 9, 7, 18, 0, 0), "Completed run"));
            Assert.AreEqual(CharacterAfterRunRewardOutcome.Available, preview.Outcome, preview.Error);
            var command = preview.Preview!.Command with { ExplicitlyConfirmed = true };
            Assert.AreEqual(CharacterAfterRunRewardOutcome.Applied, rewards.Commit(command).Outcome);

            var saved = new FileWorkspaceStore(storePath).Get(id).Value!;
            var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
            string before = System.Text.Json.JsonSerializer.Serialize(saved);
            Assert.IsTrue(CharacterCareerReputationProjector.TryRead(saved, resolver, out var reputation, out var error), error);
            Assert.AreEqual(30, reputation!.Reputation.Inputs.CareerKarma);
            Assert.AreEqual(130, rewards.Read(id).Snapshot!.AvailableKarma);
            Assert.AreEqual(4, reputation.Reputation.TotalStreetCred);
            Assert.AreEqual(3, reputation.Reputation.TotalPublicAwareness);
            Assert.IsTrue(CharacterCareerReputationRules.TryQuoteBurnStreetCred(reputation.Reputation.Inputs, out var burn));
            Assert.AreEqual(2, burn!.After.TotalStreetCred);
            Assert.AreEqual(1, burn.After.TotalNotoriety);
            Assert.AreEqual(2, burn.After.TotalPublicAwareness);
            var coldRewards = new WorkspaceCharacterAfterRunRewardService(new FileWorkspaceStore(storePath));
            Assert.AreEqual(CharacterAfterRunRewardOutcome.Replayed, coldRewards.Commit(command).Outcome);
            Assert.AreEqual(before, System.Text.Json.JsonSerializer.Serialize(new FileWorkspaceStore(storePath).Get(id).Value));
            Assert.AreEqual(1, saved.Document.AuxiliaryState.CharacterAfterRunRewardReceipts!.Count);
            Assert.AreEqual(2L, saved.ContentRevision);
        }
        finally { DeleteTempDirectory(root); }
    }

    [DataRow("<usecalculatedpublicawareness>True</usecalculatedpublicawareness>", true, true)]
    [DataRow("<usecalculatedpublicawareness>False</usecalculatedpublicawareness>", true, false)]
    [DataRow("", false, false)]
    [DataRow("<usecalculatedpublicawareness/>", false, false)]
    [DataRow("<usecalculatedpublicawareness>1</usecalculatedpublicawareness>", false, false)]
    [DataRow("<usecalculatedpublicawareness>yes</usecalculatedpublicawareness>", false, false)]
    [DataRow("<usecalculatedpublicawareness> True </usecalculatedpublicawareness>", false, false)]
    [DataRow("<usecalculatedpublicawareness enabled=\"false\">True</usecalculatedpublicawareness>", false, false)]
    [DataRow("<usecalculatedpublicawareness><value>True</value></usecalculatedpublicawareness>", false, false)]
    [DataRow("<usecalculatedpublicawareness>True</usecalculatedpublicawareness><usecalculatedpublicawareness>False</usecalculatedpublicawareness>", false, false)]
    [DataRow("<usecalculatedpublicawareness>True</usecalculatedpublicawareness><usecalculatedpublicawareness>True</usecalculatedpublicawareness>", false, false)]
    [TestMethod]
    public void Reputation_policy_requires_one_explicit_well_formed_value(string node, bool available, bool expected)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            string path = Path.Combine(root, "data", "settings.xml");
            File.WriteAllText(path, File.ReadAllText(path).Replace("</setting>", node + "</setting>", StringComparison.Ordinal));
            ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;
            Assert.AreEqual(available, context.TryResolveCareerReputationSettings(out var settings, out string raw));
            Assert.AreEqual(expected, settings.UseCalculatedPublicAwareness);
            Assert.AreEqual(available, !string.IsNullOrEmpty(raw));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Retained_reputation_context_rejects_changed_profile_and_new_context_binds_new_bytes()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            string path = Path.Combine(root, "data", "settings.xml");
            string original = File.ReadAllText(path).Replace("</setting>",
                "<usecalculatedpublicawareness>False</usecalculatedpublicawareness></setting>", StringComparison.Ordinal);
            File.WriteAllText(path, original);
            ICharacterSourceDataContext old = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(old.TryResolveCareerReputationSettings(out _, out string oldRuleState));
            File.WriteAllText(path, original.Replace("<usecalculatedpublicawareness>False", "<usecalculatedpublicawareness>True", StringComparison.Ordinal));
            Assert.IsFalse(old.TryResolveCareerReputationSettings(out _, out string stale));
            Assert.AreEqual(string.Empty, stale);
            ICharacterSourceDataContext fresh = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(fresh.TryResolveCareerReputationSettings(out var settings, out string currentRuleState));
            Assert.IsTrue(settings.UseCalculatedPublicAwareness);
            Assert.AreNotEqual(oldRuleState, currentRuleState);
            File.WriteAllText(path, File.ReadAllText(path).Replace("#,0.###", "#,0.##", StringComparison.Ordinal));
            ICharacterSourceDataContext samePolicyNewProfile = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(samePolicyNewProfile.TryResolveCareerReputationSettings(out var sameSettings, out string rebound));
            Assert.AreEqual(settings, sameSettings);
            Assert.AreNotEqual(currentRuleState, rebound, "Profile binding must cover raw profile inputs, not only the Boolean.");
            File.WriteAllText(path, original);
            Assert.IsFalse(old.TryResolveCareerReputationSettings(out _, out _), "Drifted context must not revive after A-to-B-to-A source changes.");
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Canonical_career_specialization_settings_preserve_profile_costs_and_default_group_policy()
    {
        string coreRoot = FindCoreRoot();
        ICharacterSourceDataContext context = CreateContext(
            coreRoot,
            $"<character><settings>{SettingsId}</settings></character>")!;

        Assert.IsTrue(context.TryResolveCareerSkillSpecializationSettings(
            out CharacterCareerSkillSpecializationSettings settings,
            out string rawRuleState));
        Assert.AreEqual(7, settings.KarmaActiveSpecialization);
        Assert.AreEqual(7, settings.KarmaKnowledgeSpecialization);
        Assert.IsTrue(settings.SpecializationsBreakSkillGroups,
            "The legacy CharacterSettings default is true when this optional profile node is absent.");
        Assert.IsFalse(string.IsNullOrWhiteSpace(rawRuleState));
        StringAssert.Contains(rawRuleState, SettingsId);
    }

    [TestMethod]
    public void Career_specialization_settings_resolve_nested_costs_and_reject_malformed_profile_values()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            string settingsPath = Path.Combine(root, "data", "settings.xml");
            string settingsXml = File.ReadAllText(settingsPath)
                .Replace(
                    "<karmaattribute>5</karmaattribute>",
                    "<karmaattribute>5</karmaattribute><karmaspecialization>7</karmaspecialization>"
                    + "<karmaknospecialization>5</karmaknospecialization>",
                    StringComparison.Ordinal)
                .Replace(
                    "<specializationsbreakskillgroups>True</specializationsbreakskillgroups>",
                    "<specializationsbreakskillgroups>False</specializationsbreakskillgroups>",
                    StringComparison.Ordinal);
            File.WriteAllText(settingsPath, settingsXml);

            ICharacterSourceDataContext exact = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(exact.TryResolveCareerSkillSpecializationSettings(
                out CharacterCareerSkillSpecializationSettings settings,
                out string rawRuleState));
            Assert.AreEqual(7, settings.KarmaActiveSpecialization);
            Assert.AreEqual(5, settings.KarmaKnowledgeSpecialization);
            Assert.IsFalse(settings.SpecializationsBreakSkillGroups);
            Assert.IsFalse(string.IsNullOrWhiteSpace(rawRuleState));

            File.WriteAllText(
                settingsPath,
                settingsXml.Replace(
                    "<karmaknospecialization>5</karmaknospecialization>",
                    "<karmaknospecialization>101</karmaknospecialization>",
                    StringComparison.Ordinal));
            ICharacterSourceDataContext malformed = CreateContext(root, CharacterXml())!;
            Assert.IsFalse(malformed.TryResolveCareerSkillSpecializationSettings(out _, out _));
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Canonical_career_specialization_source_is_enabled_profile_and_kind_exact()
    {
        string coreRoot = FindCoreRoot();
        ICharacterSourceDataContext context = CreateContext(
            coreRoot,
            $"<character><settings>{SettingsId}</settings></character>")!;

        Assert.IsTrue(context.TryResolveCareerSkillSpecializationSource(
            "adf31a50-b228-4e09-a09c-46ab9f5e59a1",
            CharacterCareerSkillKind.Active,
            out CharacterCareerSkillSpecializationSource active));
        Assert.AreEqual(CharacterCareerSkillKind.Active, active.Kind);
        Assert.AreEqual("Pistols", active.Name);
        Assert.AreEqual("Combat Active", active.SkillCategory);
        Assert.IsTrue(active.Options.Any(option =>
            option.Kind == CharacterCareerSkillSpecializationOptionKind.SourceCatalog
            && option.Name == "Semi-Automatics"));
        Assert.IsTrue(active.Options.Any(option =>
            option.Kind == CharacterCareerSkillSpecializationOptionKind.CombatWeapon
            && option.Name == "Ares Predator V"));
        Assert.AreEqual(
            active.Options.Count,
            active.Options.Select(option => option.OptionIdentity).Distinct(StringComparer.Ordinal).Count());
        Assert.IsTrue(active.Options.All(option => option.OptionIdentity.Length == 64));
        StringAssert.Contains(active.RawSourceState, "<name>Pistols</name>");
        StringAssert.Contains(active.RawSourceState, "<name>Ares Predator V</name>");

        Assert.IsTrue(context.TryResolveCareerSkillSpecializationSource(
            "9f348c99-27e8-47ac-a098-a8a6a54c446a",
            CharacterCareerSkillKind.Knowledge,
            out CharacterCareerSkillSpecializationSource knowledge));
        Assert.AreEqual(CharacterCareerSkillKind.Knowledge, knowledge.Kind);
        Assert.AreEqual("Administration", knowledge.Name);
        Assert.IsFalse(knowledge.Options.Any(option =>
            option.Kind == CharacterCareerSkillSpecializationOptionKind.CombatWeapon));

        Assert.IsTrue(context.TryResolveCareerSkillSpecializationSource(
            "8db5cc64-5dc4-4ae9-a56b-e0c54a6e2413",
            CharacterCareerSkillKind.Knowledge,
            out CharacterCareerSkillSpecializationSource saederKrupp));
        Assert.IsTrue(saederKrupp.Options.Any(option =>
            option.Name == "Saeder-Krupp Prime"));
        Assert.IsFalse(saederKrupp.Options.Any(option =>
            option.Name != option.Name.Trim()));
        Assert.AreEqual(
            saederKrupp.Options.Count,
            saederKrupp.Options.Select(option => option.Name)
                .Distinct(StringComparer.Ordinal).Count());

        Assert.IsFalse(context.TryResolveCareerSkillSpecializationSource(
            active.SourceSkillId,
            CharacterCareerSkillKind.Knowledge,
            out _));
        Assert.IsFalse(context.TryResolveCareerSkillSpecializationSource(
            Guid.Empty.ToString("D"),
            CharacterCareerSkillKind.Active,
            out _));
        Assert.IsFalse(context.TryResolveCareerSkillSpecializationSource(
            active.SourceSkillId,
            (CharacterCareerSkillKind)99,
            out _));
    }

    [TestMethod]
    public void Career_specialization_source_fails_closed_when_its_book_is_not_enabled()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            string settingsPath = Path.Combine(root, "data", "settings.xml");
            File.WriteAllText(
                settingsPath,
                File.ReadAllText(settingsPath).Replace(
                    "<book>SR5</book>",
                    string.Empty,
                    StringComparison.Ordinal));

            ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;
            Assert.IsFalse(context.TryResolveCareerSkillSpecializationSource(
                "40c72109-8924-45ca-a4d7-255b75e6a6b0",
                CharacterCareerSkillKind.Active,
                out _));
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Canonical_priority_profile_projects_digest_bound_rank_and_creation_karma_authority()
    {
        string coreRoot = FindCoreRoot();
        ICharacterSourceDataContext context = CreateContext(
            coreRoot,
            $"<character><settings>{SettingsId}</settings></character>")!;

        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
            out CharacterCreationPrerequisiteAuthority authority));
        Assert.IsTrue(authority.IsAuthoritative, string.Join(",", authority.Blockers));
        Assert.AreEqual(CharacterCreationBuildMethods.Priority, authority.BuildMethod);
        Assert.AreEqual(25, authority.CreationKarmaTotal);
        CollectionAssert.AreEqual(
            new[] { "A", "B", "C", "D", "E" },
            authority.PriorityArray.ToArray());
        Assert.AreEqual("Standard", authority.PriorityTable);
        Assert.AreEqual(10, authority.SumToTenTarget);
        Assert.AreEqual(CanonicalPrioritiesDigest, authority.RawPrioritiesXmlDigest);
        Assert.AreEqual(CanonicalMetatypesDigest, authority.RawMetatypesXmlDigest);
        Assert.IsTrue(CharacterCreationPrerequisiteAuthorityDigest.IsCanonical(
            authority.SelectedCustomDataInputsDigest));
        Assert.AreEqual(1, authority.MaxNumberMaxAttributesCreate);
        Assert.AreEqual(5, authority.KarmaAttribute);
        Assert.IsFalse(authority.AlternateMetatypeAttributeKarma);
        Assert.IsFalse(authority.ReverseAttributePriorityOrder);
        Assert.HasCount(25, authority.Options);
        CharacterCreationPriorityOptionProjection attributesA = authority.Options.Single(option =>
            option.CategoryId == CharacterCreationPriorityCategoryIds.Attributes
            && option.Rank == "A");
        Assert.AreEqual(24, attributesA.BaseNormalAttributePoints);
        int[] expectedActive = [46, 36, 28, 22, 18];
        int[] expectedGroups = [10, 5, 2, 0, 0];
        for (int index = 0; index < authority.PriorityArray.Count; index++)
        {
            CharacterCreationPriorityOptionProjection skills = authority.Options.Single(option =>
                option.CategoryId == CharacterCreationPriorityCategoryIds.Skills
                && option.Rank == authority.PriorityArray[index]);
            Assert.AreEqual(expectedActive[index], skills.BaseActiveSkillPoints);
            Assert.AreEqual(expectedGroups[index], skills.BaseSkillGroupPoints);
        }
        Assert.IsTrue(context.TryResolveCreationSkillsAuthority(
            out CharacterCreationSkillsAuthority skillsAuthority));
        Assert.IsTrue(
            skillsAuthority.IsAuthoritative,
            $"{string.Join(",", skillsAuthority.Blockers)}; active={skillsAuthority.ActiveSkills.Count}; "
            + $"knowledge={skillsAuthority.KnowledgeSkills.Count}; groups={skillsAuthority.SkillGroups.Count}; "
            + $"expression={skillsAuthority.KnowledgePointsExpression}");
        Assert.AreEqual(76, skillsAuthority.ActiveSkills.Count);
        Assert.AreEqual(195, skillsAuthority.KnowledgeSkills.Count);
        Assert.IsTrue(skillsAuthority.ActiveSkills.Concat(skillsAuthority.KnowledgeSkills).All(skill =>
            skill.Specializations.Select(option => option.Name)
                .Distinct(StringComparer.Ordinal)
                .Count() == skill.Specializations.Count));
        CharacterCreationSkillCatalogEntry running = skillsAuthority.ActiveSkills.Single(skill =>
            string.Equals(skill.Name, "Running", StringComparison.Ordinal));
        CharacterCreationSkillCatalogEntry swimming = skillsAuthority.ActiveSkills.Single(skill =>
            string.Equals(skill.Name, "Swimming", StringComparison.Ordinal));
        CharacterCreationSkillCatalogEntry flight = skillsAuthority.ActiveSkills.Single(skill =>
            string.Equals(skill.Name, "Flight", StringComparison.Ordinal));
        Assert.IsTrue(running.RequiresGroundMovement);
        Assert.IsTrue(swimming.RequiresSwimMovement);
        Assert.IsTrue(flight.RequiresFlyMovement);
        Assert.AreEqual("({INTUnaug} + {LOGUnaug}) * 2", skillsAuthority.KnowledgePointsExpression);
        Assert.AreEqual(6, skillsAuthority.MaxActiveSkillRatingCreate);
        Assert.AreEqual(6, skillsAuthority.MaxKnowledgeSkillRatingCreate);
        Assert.AreEqual(6, skillsAuthority.MaxSkillGroupRatingCreate);
        Assert.AreEqual(1, skillsAuthority.BaseNativeLanguageLimit);
        Assert.IsTrue(CharacterCreationSkillsDigest.IsCanonical(skillsAuthority.AuthorityDigest));
        Assert.IsTrue(CharacterCreationSkillsDraftIntegrity.IsValidAuthority(skillsAuthority));
        CharacterCreationPriorityOptionProjection heritageE = authority.Options.Single(option =>
            option.CategoryId == CharacterCreationPriorityCategoryIds.Heritage
            && option.Rank == "E");
        CharacterCreationPriorityHeritageOptionProjection human = heritageE.HeritageOptions.Single(option =>
            option.MetatypeName == "Human" && option.MetavariantName is null);
        Assert.IsTrue(human.IsEnabled, string.Join(",", human.Blockers));
        Assert.AreEqual(1, human.SpecialAttributePoints);
        Assert.IsFalse(human.HalvesNormalAttributePoints);
        Assert.IsTrue(human.Movement.Walk.Ground > 0m);
        Assert.IsTrue(human.Movement.Walk.Swim > 0m);
        Assert.AreEqual(0m, human.Movement.Walk.Fly);
        CharacterCreationPrerequisiteAuthority movementDrift = authority with
        {
            Options = authority.Options.Select(option => option.SourceId == heritageE.SourceId
                ? option with
                {
                    HeritageOptions = option.HeritageOptions.Select(heritage =>
                        heritage.SelectionId == human.SelectionId
                            ? heritage with
                            {
                                Movement = heritage.Movement with
                                {
                                    Walk = heritage.Movement.Walk with
                                    {
                                        Fly = heritage.Movement.Walk.Fly + 1m
                                    }
                                }
                            }
                            : heritage).ToArray()
                }
                : option).ToArray(),
            AuthorityDigest = string.Empty
        };
        Assert.AreNotEqual(
            authority.AuthorityDigest,
            CharacterCreationPrerequisiteAuthorityDigest.Compute(movementDrift));
        Assert.HasCount(13, human.Attributes);
        CharacterCreationPriorityHeritageOptionProjection oni = authority.Options.Single(option =>
                option.CategoryId == CharacterCreationPriorityCategoryIds.Heritage
                && option.Rank == "C")
            .HeritageOptions.Single(option =>
                option.MetatypeName == "Ork" && option.MetavariantName == "Oni");
        Assert.AreEqual(CharacterCreationPriorityChildKinds.Metavariant, oni.Kind);
        Assert.AreEqual(-4, oni.KarmaCost);
        Assert.IsFalse(oni.IsEnabled);
        CollectionAssert.Contains(
            oni.Blockers.ToList(),
            CharacterCreationPrerequisiteBlockers.HeritageSelectionUnsupported);
        Assert.IsTrue(CharacterCreationPrerequisiteAuthorityDigest.IsCanonical(
            oni.PriorityChildNodeDigest));
        Assert.IsTrue(CharacterCreationPrerequisiteAuthorityDigest.IsCanonical(
            oni.MetatypeSourceNodeDigest));
        CharacterCreationPriorityOptionProjection talentE = authority.Options.Single(option =>
            option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
            && option.Rank == "E");
        Assert.IsTrue(talentE.TalentOptions.Single(option => option.Value == "Mundane").IsEnabled);
        Assert.IsFalse(talentE.TalentOptions.Single(option => option.Value == "A.I.").IsEnabled);
        CharacterCreationPriorityHeritageOptionProjection halved = authority.Options
            .Where(option => option.CategoryId == CharacterCreationPriorityCategoryIds.Heritage)
            .SelectMany(option => option.HeritageOptions)
            .First(option => option.HalvesNormalAttributePoints);
        Assert.IsFalse(halved.IsEnabled);
        Assert.IsTrue(CharacterCreationPrerequisiteAuthorityDigest.IsCanonical(
            halved.MetatypeSourceNodeDigest));
        Assert.IsTrue(CharacterCreationPrerequisiteAuthorityDigest.EqualsFixedTime(
            authority.AuthorityDigest,
            CharacterCreationPrerequisiteAuthorityDigest.Compute(authority)));

        ICharacterSourceDataContext duplicateRanks = CreateContext(
            coreRoot,
            $"<character><settings>{CanonicalStreetScumSettingsId}</settings></character>")!;
        Assert.IsTrue(duplicateRanks.TryResolveCreationPrerequisiteAuthority(
            out CharacterCreationPrerequisiteAuthority streetScum));
        Assert.IsTrue(streetScum.IsAuthoritative, string.Join(",", streetScum.Blockers));
        CollectionAssert.AreEqual(
            new[] { "B", "C", "D", "E", "E" },
            streetScum.PriorityArray.ToArray());
        Assert.HasCount(20, streetScum.Options);
    }

    [TestMethod]
    [DataRow(SettingsId)]
    [DataRow(CanonicalSumToTenSettingsId)]
    public void Canonical_heritage_node_digests_remain_exact_for_every_rank_and_variant(string settingsId)
    {
        string root = FindCoreRoot();
        var context = CreateContext(root, $"<character><settings>{settingsId}</settings></character>")!;
        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var authority));
        Assert.IsTrue(authority.IsAuthoritative, string.Join(",", authority.Blockers));
        XDocument priorities = LoadDigestSource(Path.Combine(root, "Chummer", "data", "priorities.xml"));
        XDocument metatypes = LoadDigestSource(Path.Combine(root, "Chummer", "data", "metatypes.xml"));
        AssertHeritageNodeDigests(authority, priorities, metatypes);
        var humans = authority.Options.SelectMany(option => option.HeritageOptions)
            .Where(option => option.MetatypeName == "Human" && option.MetavariantName is null).ToArray();
        Assert.HasCount(5, humans);
        Assert.AreEqual(1, humans.Select(option => option.MetatypeSourceNodeDigest).Distinct().Count());
        Assert.AreEqual(5, humans.Select(option => option.SelectionId).Distinct().Count());
        Assert.IsTrue(humans.Select(option => option.PriorityChildNodeDigest).Distinct().Count() > 1,
            "A shared source node must not replace rank-specific priority child bytes.");
    }

    [TestMethod]
    public void Heritage_node_digest_reuse_does_not_conflate_source_ids_or_survive_source_changes()
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "priorities.xml", "metatypes.xml", "skills.xml");
            string path = Path.Combine(root, "data", "metatypes.xml");
            XDocument metatypes = LoadDigestSource(path);
            XElement human = metatypes.Root!.Element("metatypes")!.Elements("metatype")
                .Single(node => node.Element("name")?.Value == "Human");
            XElement elf = metatypes.Root.Element("metatypes")!.Elements("metatype")
                .Single(node => node.Element("name")?.Value == "Elf");
            elf.Element("id")!.Value = human.Element("id")!.Value;
            metatypes.Save(path);
            var originalContext = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(originalContext.TryResolveCreationPrerequisiteAuthority(out var original));
            var options = original.Options.SelectMany(option => option.HeritageOptions).ToArray();
            var originalHuman = options.First(option => option.MetatypeName == "Human" && option.MetavariantName is null);
            var originalElf = options.First(option => option.MetatypeName == "Elf" && option.MetavariantName is null);
            Assert.AreEqual(originalHuman.MetatypeSourceId, originalElf.MetatypeSourceId);
            Assert.AreNotEqual(originalHuman.MetatypeSourceNodeDigest, originalElf.MetatypeSourceNodeDigest,
                "Distinct source objects with identical IDs still bind different XML bytes.");
            AssertHeritageNodeDigests(original, LoadDigestSource(Path.Combine(root, "data", "priorities.xml")), LoadDigestSource(path));

            human.Add(new XComment("source identity remains; nested bytes change: ä ñ"));
            metatypes.Save(path);
            Assert.IsFalse(originalContext.TryResolveCreationPrerequisiteAuthority(out var stale)
                && stale.IsAuthoritative, "Memoization must not mask the existing source-drift rejection.");
            var freshContext = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(freshContext.TryResolveCreationPrerequisiteAuthority(out var changed));
            var freshOptions = changed.Options.SelectMany(option => option.HeritageOptions).ToArray();
            var changedHuman = freshOptions.First(option => option.MetatypeName == "Human" && option.MetavariantName is null);
            var changedElf = freshOptions.First(option => option.MetatypeName == "Elf" && option.MetavariantName is null);
            Assert.AreNotEqual(originalHuman.MetatypeSourceNodeDigest, changedHuman.MetatypeSourceNodeDigest);
            Assert.AreEqual(originalElf.MetatypeSourceNodeDigest, changedElf.MetatypeSourceNodeDigest);
            AssertHeritageNodeDigests(changed, LoadDigestSource(Path.Combine(root, "data", "priorities.xml")), LoadDigestSource(path));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Heritage_node_digest_reuse_keeps_missing_and_ambiguous_sources_disabled(bool duplicate)
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "priorities.xml", "metatypes.xml", "skills.xml");
            string path = Path.Combine(root, "data", "metatypes.xml");
            XDocument metatypes = LoadDigestSource(path);
            XElement human = metatypes.Root!.Element("metatypes")!.Elements("metatype")
                .Single(node => node.Element("name")?.Value == "Human");
            if (duplicate) human.AddAfterSelf(new XElement(human));
            else human.Remove();
            metatypes.Save(path);
            var context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var authority));
            var humans = authority.Options.SelectMany(option => option.HeritageOptions)
                .Where(option => option.MetatypeName == "Human" && option.MetavariantName is null).ToArray();
            Assert.HasCount(5, humans);
            Assert.IsTrue(humans.All(option => !option.IsEnabled && option.MetatypeSourceNodeDigest == string.Empty));
            AssertHeritageNodeDigests(authority, LoadDigestSource(Path.Combine(root, "data", "priorities.xml")), LoadDigestSource(path));
        }
        finally { DeleteTempDirectory(root); }
    }

    private static void AssertHeritageNodeDigests(CharacterCreationPrerequisiteAuthority authority,
        XDocument priorities, XDocument metatypes)
    {
        int observed = 0;
        foreach (var rank in authority.Options.Where(option => option.CategoryId == CharacterCreationPriorityCategoryIds.Heritage))
        {
            XElement row = priorities.Root!.Element("priorities")!.Elements("priority")
                .Single(node => node.Element("id")?.Value == rank.SourceId);
            XElement[] priorityChildren = row.Element("metatypes")!.Elements("metatype")
                .SelectMany(node => new[] { node }.Concat(node.Element("metavariants")?.Elements("metavariant") ?? []))
                .ToArray();
            Assert.AreEqual(priorityChildren.Length, rank.HeritageOptions.Count);
            for (int index = 0; index < priorityChildren.Length; index++)
            {
                var option = rank.HeritageOptions[index];
                Assert.AreEqual($"{rank.SourceId}:heritage:{index}", option.SelectionId);
                Assert.AreEqual(ExactNodeDigest(priorityChildren[index]), option.PriorityChildNodeDigest);
                XElement[] matches = metatypes.Root!.Element("metatypes")!.Elements("metatype")
                    .Where(node => node.Element("name")?.Value == option.MetatypeName).ToArray();
                if (matches.Length == 1 && option.MetavariantName is not null)
                    matches = matches[0].Element("metavariants")?.Elements("metavariant")
                        .Where(node => node.Element("name")?.Value == option.MetavariantName).ToArray() ?? [];
                Assert.AreEqual(matches.Length == 1 ? ExactNodeDigest(matches[0]) : string.Empty,
                    option.MetatypeSourceNodeDigest, option.SelectionId);
                observed++;
            }
        }
        Assert.AreEqual(853, observed, "Include disabled and metavariant rows, not only the selected Human.");
    }

    private static string ExactNodeDigest(XElement node) => "sha256:" + Convert.ToHexStringLower(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            node.ToString(SaveOptions.DisableFormatting))));

    private static XDocument LoadDigestSource(string path)
    {
        // Match the input whitespace contract, not the projector implementation:
        // the explicit reader retains whitespace that XDocument.Load(path) omits.
        using var reader = System.Xml.XmlReader.Create(path, new System.Xml.XmlReaderSettings
        {
            DtdProcessing = System.Xml.DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreWhitespace = false
        });
        return XDocument.Load(reader, LoadOptions.None);
    }

    [TestMethod]
    [DataRow(SettingsId)]
    [DataRow(CanonicalSumToTenSettingsId)]
    public void Prerequisite_projection_cache_detaches_every_collection_on_miss_and_hit(string settingsId)
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null));
        using var operation = resolver.CreateOperationScope();
        var context = operation.TryCreateContext($"<character><settings>{settingsId}</settings></character>");
        Assert.IsNotNull(context);
        var first = ReadPrerequisiteProjection(context);
        string expected = ProjectionJson(first);
        var firstGraph = CaptureProjectionCollections(first);
        AssertProjectionCollectionCoverage(firstGraph);
        Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics!.PrerequisiteProjectionCount);
        int validationReads = resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount;

        // Capture the complete graph before nulling outer array elements. Otherwise
        // Options/RankWeights poisoning would silently skip nested grant coverage.
        PoisonProjectionCollections(firstGraph);
        Assert.AreNotEqual(expected, ProjectionJson(first));
        var second = ReadPrerequisiteProjection(context);
        Assert.AreEqual(expected, ProjectionJson(second), "The first return must not expose the private cache graph.");
        var secondGraph = CaptureProjectionCollections(second);
        AssertProjectionCollectionsDetached(firstGraph, secondGraph);
        Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics.PrerequisiteProjectionCount);
        Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validationReads,
            "A projection hit must still perform live input validation.");
        validationReads = resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount;

        PoisonProjectionCollections(secondGraph);
        var third = ReadPrerequisiteProjection(context);
        Assert.AreEqual(expected, ProjectionJson(third), "A hit must not expose the private cache graph either.");
        AssertProjectionCollectionsDetached(secondGraph, CaptureProjectionCollections(third));
        Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics.PrerequisiteProjectionCount);
        Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validationReads);
        AssertHeritageNodeDigests(third,
            LoadDigestSource(Path.Combine(root, "Chummer", "data", "priorities.xml")),
            LoadDigestSource(Path.Combine(root, "Chummer", "data", "metatypes.xml")));
    }

    [TestMethod]
    [DataRow(SettingsId)]
    [DataRow(CanonicalSumToTenSettingsId)]
    [DataRow(CanonicalLifeModuleSettingsId)]
    public void Prerequisite_projection_warm_read_copies_result_not_source_documents(string settingsId)
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null));
        using var operation = resolver.CreateOperationScope();
        var context = operation.TryCreateContext($"<character><settings>{settingsId}</settings></character>");
        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var first));
        string expected = ProjectionJson(first);
        var firstGraph = CaptureProjectionCollections(first);
        int validations = resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool resolved = context.TryResolveCreationPrerequisiteAuthority(out var second);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.IsTrue(resolved);
        Assert.AreEqual(expected, ProjectionJson(second));
        AssertProjectionCollectionsDetached(firstGraph, CaptureProjectionCollections(second));
        Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics.PrerequisiteProjectionCount);
        Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validations,
            "Allocation savings must not skip current source-byte validation.");
        Console.WriteLine($"prerequisite-warm-read profile={settingsId} allocated={allocated}");
        // Copying the three complete cached XML trees costs over 4 MB, even
        // though only the detached projected result is needed by this caller.
        Assert.IsLessThan(2_000_000L, allocated,
            $"A warm prerequisite read allocated {allocated:N0} bytes.");
    }

    [TestMethod]
    [DataRow("settings.xml")]
    [DataRow("priorities.xml")]
    [DataRow("metatypes.xml")]
    [DataRow("skills.xml")]
    public void Prerequisite_projection_reuse_revalidates_even_inside_active_snapshot(string fileName)
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "priorities.xml", "metatypes.xml", "skills.xml");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            using var operation = resolver.CreateOperationScope();
            var context = operation.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);
            ReadPrerequisiteProjection(context);
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.NonPublic;
            var inputs = context.GetType().GetField("_sourceInputs", flags)!.GetValue(context)!;
            using var active = (IDisposable)inputs.GetType().GetMethod("Enter", Type.EmptyTypes)!.Invoke(inputs, null)!;
            int validations = resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;
            ReadPrerequisiteProjection(context);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validations,
                "Nested cache reuse needs a fresh admission, not only an outer Enter.");

            string path = Path.Combine(root, "data", fileName);
            byte[] original = File.ReadAllBytes(path);
            File.AppendAllText(path, "\n");
            Assert.IsFalse(context.TryResolveCreationPrerequisiteAuthority(out var changed) && changed.IsAuthoritative);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.SourceDriftDetected);
            File.WriteAllBytes(path, original);
            Assert.IsFalse(context.TryResolveCreationPrerequisiteAuthority(out var restored) && restored.IsAuthoritative,
                "Restoring bytes must not revive the poisoned projection, including inside the active snapshot.");
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Prerequisite_projection_cache_parallel_calls_do_not_share_returned_arrays(bool warm)
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null));
        using var operation = resolver.CreateOperationScope();
        var context = operation.TryCreateContext(CharacterXml());
        Assert.IsNotNull(context);
        if (warm) ReadPrerequisiteProjection(context);
        var calls = Enumerable.Range(0, 3).Select(_ => Task.Run(() => ReadPrerequisiteProjection(context))).ToArray();
        var results = await Task.WhenAll(calls); // Join every call before observing/mutating results.
        string expected = ProjectionJson(results[0]);
        var graphs = results.Select(CaptureProjectionCollections).ToArray();
        for (int index = 0; index < results.Length; index++)
        {
            Assert.AreEqual(expected, ProjectionJson(results[index]));
            AssertProjectionCollectionCoverage(graphs[index]);
            for (int other = index + 1; other < results.Length; other++)
                AssertProjectionCollectionsDetached(graphs[index], graphs[other]);
        }
        int builds = resolver.LastSourceInputSnapshotDiagnostics!.PrerequisiteProjectionCount;
        Assert.IsTrue(warm ? builds == 1 : builds >= 1 && builds <= calls.Length,
            "Only concurrent cold misses may perform duplicate equivalent projections.");
        int validationReads = resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount;
        PoisonProjectionCollections(graphs[0]);
        for (int index = 1; index < results.Length; index++)
            Assert.AreEqual(expected, ProjectionJson(results[index]));
        var after = ReadPrerequisiteProjection(context);
        Assert.AreEqual(expected, ProjectionJson(after));
        AssertProjectionCollectionsDetached(graphs[0], CaptureProjectionCollections(after));
        Assert.AreEqual(builds, resolver.LastSourceInputSnapshotDiagnostics.PrerequisiteProjectionCount);
        Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validationReads);
    }

    [TestMethod]
    [DataRow("settings.xml")]
    [DataRow("priorities.xml")]
    [DataRow("metatypes.xml")]
    [DataRow("skills.xml")]
    public void Prerequisite_projection_cache_cannot_revive_after_observed_source_drift(string fileName)
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "priorities.xml", "metatypes.xml", "skills.xml");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            using var operation = resolver.CreateOperationScope();
            var context = operation.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);
            string expected = ProjectionJson(ReadPrerequisiteProjection(context));
            Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics!.PrerequisiteProjectionCount);
            string path = Path.Combine(root, "data", fileName);
            byte[] original = File.ReadAllBytes(path);
            DateTime timestamp = File.GetLastWriteTimeUtc(path);
            File.AppendAllText(path, "\n");
            Assert.IsFalse(context.TryResolveCreationPrerequisiteAuthority(out var drifted) && drifted.IsAuthoritative);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.SourceDriftDetected);
            Assert.IsNull(operation.TryCreateContext(CharacterXml()), "The operation must retain its observed drift.");

            File.WriteAllBytes(path, original);
            File.SetLastWriteTimeUtc(path, timestamp);
            Assert.IsFalse(context.TryResolveCreationPrerequisiteAuthority(out var restored) && restored.IsAuthoritative);
            Assert.IsNull(operation.TryCreateContext(CharacterXml()), "Restoring bytes cannot revive the old operation.");
            using var freshOperation = resolver.CreateOperationScope();
            var fresh = freshOperation.TryCreateContext(CharacterXml());
            Assert.IsNotNull(fresh);
            Assert.AreNotSame(context, fresh);
            Assert.AreEqual(0, resolver.LastSourceInputSnapshotDiagnostics!.PrerequisiteProjectionCount,
                "A fresh action/context must not inherit the previous projection cache.");
            Assert.AreEqual(expected, ProjectionJson(ReadPrerequisiteProjection(fresh)));
            Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics.PrerequisiteProjectionCount);
            Assert.IsFalse(resolver.LastSourceInputSnapshotDiagnostics.SourceDriftDetected);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Prerequisite_projection_cache_does_not_store_non_authoritative_results()
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "priorities.xml", "metatypes.xml", "skills.xml");
            string path = Path.Combine(root, "data", "priorities.xml");
            XDocument document = LoadDigestSource(path);
            document.Root!.Element("categories")!.Remove();
            document.Save(path);
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            var context = resolver.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var first));
            Assert.IsFalse(first.IsAuthoritative);
            CollectionAssert.Contains(first.Blockers.ToArray(), CharacterCreationPrerequisiteBlockers.PriorityCategoriesInvalid);
            string expected = ProjectionJson(first);
            ((string[])first.Blockers)[0] = "caller-poison";
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var second));
            Assert.AreEqual(expected, ProjectionJson(second));
            Assert.AreEqual(2, resolver.LastSourceInputSnapshotDiagnostics!.PrerequisiteProjectionCount);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Life_module_prerequisite_projection_reuses_only_the_detached_method_rejection()
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null));
        string xml = $"<character><settings>{CanonicalLifeModuleSettingsId}</settings></character>";
        using var operation = resolver.CreateOperationScope();
        var context = operation.TryCreateContext(xml);
        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var first));
        Assert.IsFalse(first.IsAuthoritative);
        CollectionAssert.AreEqual(new[] { CharacterCreationPrerequisiteBlockers.BuildMethodUnsupported }, first.Blockers.ToArray());
        string expected = ProjectionJson(first);
        var graph = CaptureProjectionCollections(first);
        AssertProjectionCollectionCoverage(graph);
        int validations = resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;
        PoisonProjectionCollections(graph);

        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var second));
        Assert.AreEqual(expected, ProjectionJson(second));
        Assert.IsFalse(second.IsAuthoritative, "Reusing an observation must never authorize a Priority editor for Life Modules.");
        AssertProjectionCollectionsDetached(graph, CaptureProjectionCollections(second));
        Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics.PrerequisiteProjectionCount,
            "The known method rejection should not rebuild the entire Priority catalog on every dependent read.");
        Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validations);
        PoisonProjectionCollections(CaptureProjectionCollections(second));
        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var third));
        Assert.AreEqual(expected, ProjectionJson(third));
        Assert.AreEqual(third.AuthorityDigest, CharacterCreationPrerequisiteAuthorityDigest.Compute(third));

        using var freshOperation = resolver.CreateOperationScope();
        var fresh = freshOperation.TryCreateContext(xml);
        Assert.IsNotNull(fresh);
        Assert.AreEqual(0, resolver.LastSourceInputSnapshotDiagnostics!.PrerequisiteProjectionCount);
        Assert.IsTrue(fresh.TryResolveCreationPrerequisiteAuthority(out var freshResult));
        Assert.AreEqual(expected, ProjectionJson(freshResult));
        Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics.PrerequisiteProjectionCount);
    }

    [TestMethod]
    [DataRow("settings.xml")]
    [DataRow("priorities.xml")]
    [DataRow("metatypes.xml")]
    [DataRow("skills.xml")]
    public void Life_module_method_rejection_cache_still_observes_source_drift_and_ABA(string fileName)
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "priorities.xml", "metatypes.xml", "skills.xml");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            string xml = $"<character><settings>{CanonicalLifeModuleSettingsId}</settings></character>";
            using var operation = resolver.CreateOperationScope();
            var context = operation.TryCreateContext(xml);
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var initial));
            string expected = ProjectionJson(initial);
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var warmed));
            Assert.AreEqual(expected, ProjectionJson(warmed));
            Assert.AreEqual(1, resolver.LastSourceInputSnapshotDiagnostics!.PrerequisiteProjectionCount);
            string path = Path.Combine(root, "data", fileName);
            byte[] original = File.ReadAllBytes(path);
            DateTime timestamp = File.GetLastWriteTimeUtc(path);
            File.AppendAllText(path, "\n");
            bool observed = context.TryResolveCreationPrerequisiteAuthority(out var drifted);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.SourceDriftDetected);
            Assert.IsFalse(observed && ProjectionJson(drifted) == expected);
            Assert.IsNull(operation.TryCreateContext(xml));
            File.WriteAllBytes(path, original);
            File.SetLastWriteTimeUtc(path, timestamp);
            observed = context.TryResolveCreationPrerequisiteAuthority(out var restored);
            Assert.IsFalse(observed && ProjectionJson(restored) == expected);
            Assert.IsNull(operation.TryCreateContext(xml), "Restoring source bytes cannot revive the old observation.");
            using var freshOperation = resolver.CreateOperationScope();
            var fresh = freshOperation.TryCreateContext(xml);
            Assert.IsNotNull(fresh);
            Assert.IsTrue(fresh.TryResolveCreationPrerequisiteAuthority(out var clean));
            Assert.AreEqual(expected, ProjectionJson(clean));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Life_module_method_rejection_does_not_cache_additional_invalid_source_blockers()
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(root, "settings.xml", "priorities.xml", "metatypes.xml", "skills.xml");
            string path = Path.Combine(root, "data", "priorities.xml");
            XDocument document = LoadDigestSource(path);
            document.Root!.Element("categories")!.Remove();
            document.Save(path);
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            var context = resolver.TryCreateContext($"<character><settings>{CanonicalLifeModuleSettingsId}</settings></character>");
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var first));
            CollectionAssert.Contains(first.Blockers.ToArray(), CharacterCreationPrerequisiteBlockers.PriorityCategoriesInvalid);
            Assert.IsFalse(first.IsAuthoritative);
            string expected = ProjectionJson(first);
            ((string[])first.Blockers)[0] = "caller-poison";
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var second));
            Assert.AreEqual(expected, ProjectionJson(second));
            Assert.AreEqual(2, resolver.LastSourceInputSnapshotDiagnostics!.PrerequisiteProjectionCount);
        }
        finally { DeleteTempDirectory(root); }
    }

    private static CharacterCreationPrerequisiteAuthority ReadPrerequisiteProjection(ICharacterSourceDataContext context)
    {
        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var authority));
        Assert.IsTrue(authority.IsAuthoritative, string.Join(",", authority.Blockers));
        Assert.AreEqual(authority.AuthorityDigest, CharacterCreationPrerequisiteAuthorityDigest.Compute(authority));
        return authority;
    }

    private static string ProjectionJson(CharacterCreationPrerequisiteAuthority authority) =>
        System.Text.Json.JsonSerializer.Serialize(authority);

    private sealed record ProjectionCollection(string Kind, Array Values);

    private static Dictionary<string, ProjectionCollection> CaptureProjectionCollections(
        CharacterCreationPrerequisiteAuthority authority)
    {
        var result = new Dictionary<string, ProjectionCollection>(StringComparer.Ordinal);
        void Add<T>(string path, string kind, IReadOnlyList<T> values)
        {
            var array = values as T[];
            Assert.IsNotNull(array, $"Expected a detached array at {path}.");
            result.Add(path, new(kind, array));
        }
        Add("PriorityArray", "authority.PriorityArray", authority.PriorityArray);
        Add("RankWeights", "authority.RankWeights", authority.RankWeights);
        Add("Options", "authority.Options", authority.Options);
        Add("SourceAnchorIds", "authority.SourceAnchorIds", authority.SourceAnchorIds);
        Add("Blockers", "authority.Blockers", authority.Blockers);
        for (int rank = 0; rank < authority.RankWeights.Count; rank++)
            Add($"RankWeights[{rank}].SourceAnchorIds", "rank.SourceAnchorIds", authority.RankWeights[rank].SourceAnchorIds);
        for (int optionIndex = 0; optionIndex < authority.Options.Count; optionIndex++)
        {
            var option = authority.Options[optionIndex];
            string optionPath = $"Options[{optionIndex}]";
            Add(optionPath + ".SourceAnchorIds", "priority.SourceAnchorIds", option.SourceAnchorIds);
            Add(optionPath + ".HeritageOptions", "priority.HeritageOptions", option.HeritageOptions);
            Add(optionPath + ".TalentOptions", "priority.TalentOptions", option.TalentOptions);
            for (int index = 0; index < option.HeritageOptions.Count; index++)
            {
                var heritage = option.HeritageOptions[index];
                string path = $"{optionPath}.HeritageOptions[{index}]";
                Add(path + ".Attributes", "heritage.Attributes", heritage.Attributes);
                Add(path + ".Blockers", "heritage.Blockers", heritage.Blockers);
                Add(path + ".SourceAnchorIds", "heritage.SourceAnchorIds", heritage.SourceAnchorIds);
            }
            for (int index = 0; index < option.TalentOptions.Count; index++)
            {
                var talent = option.TalentOptions[index];
                string path = $"{optionPath}.TalentOptions[{index}]";
                Add(path + ".GrantedQualities", "talent.GrantedQualities", talent.GrantedQualities);
                Add(path + ".Blockers", "talent.Blockers", talent.Blockers);
                Add(path + ".SourceAnchorIds", "talent.SourceAnchorIds", talent.SourceAnchorIds);
                if (talent.ActiveSkillGrant is { } active)
                {
                    string grantPath = path + ".ActiveSkillGrant";
                    Add(grantPath + ".Options", "active.Options", active.Options);
                    Add(grantPath + ".Blockers", "active.Blockers", active.Blockers);
                    Add(grantPath + ".SourceAnchorIds", "active.SourceAnchorIds", active.SourceAnchorIds);
                    Add(grantPath + ".SpecificSkillChoiceNames", "active.SpecificSkillChoiceNames", active.SpecificSkillChoiceNames);
                    for (int choice = 0; choice < active.Options.Count; choice++)
                    {
                        string choicePath = $"{grantPath}.Options[{choice}]";
                        Add(choicePath + ".SourceAnchorIds", "activeChoice.SourceAnchorIds", active.Options[choice].SourceAnchorIds);
                        Add(choicePath + ".Blockers", "activeChoice.Blockers", active.Options[choice].Blockers);
                    }
                }
                if (talent.SkillGroupGrant is { } group)
                {
                    string grantPath = path + ".SkillGroupGrant";
                    Add(grantPath + ".Options", "group.Options", group.Options);
                    Add(grantPath + ".Blockers", "group.Blockers", group.Blockers);
                    Add(grantPath + ".SourceAnchorIds", "group.SourceAnchorIds", group.SourceAnchorIds);
                    Add(grantPath + ".RequestedGroupNames", "group.RequestedGroupNames", group.RequestedGroupNames);
                    for (int choice = 0; choice < group.Options.Count; choice++)
                    {
                        string choicePath = $"{grantPath}.Options[{choice}]";
                        Add(choicePath + ".MemberSkillSourceIds", "groupChoice.MemberSkillSourceIds", group.Options[choice].MemberSkillSourceIds);
                        Add(choicePath + ".SourceAnchorIds", "groupChoice.SourceAnchorIds", group.Options[choice].SourceAnchorIds);
                    }
                }
            }
        }
        return result;
    }

    private static void AssertProjectionCollectionCoverage(Dictionary<string, ProjectionCollection> graph)
    {
        string[] expectedKinds =
        [
            "authority.PriorityArray", "authority.RankWeights", "authority.Options", "authority.SourceAnchorIds", "authority.Blockers",
            "rank.SourceAnchorIds", "priority.SourceAnchorIds", "priority.HeritageOptions", "priority.TalentOptions",
            "heritage.Attributes", "heritage.Blockers", "heritage.SourceAnchorIds",
            "talent.GrantedQualities", "talent.Blockers", "talent.SourceAnchorIds",
            "active.Options", "active.Blockers", "active.SourceAnchorIds", "active.SpecificSkillChoiceNames",
            "activeChoice.SourceAnchorIds", "activeChoice.Blockers",
            "group.Options", "group.Blockers", "group.SourceAnchorIds", "group.RequestedGroupNames",
            "groupChoice.MemberSkillSourceIds", "groupChoice.SourceAnchorIds"
        ];
        CollectionAssert.AreEquivalent(expectedKinds, graph.Values.Select(item => item.Kind).Distinct().ToArray());
        Assert.IsTrue(graph.Values.Any(item => item.Values.Length == 0));
        Assert.IsTrue(graph.Values.Any(item => item.Kind == "active.Options" && item.Values.Length > 0));
        Assert.IsTrue(graph.Values.Any(item => item.Kind == "group.Options" && item.Values.Length > 0));
        Console.WriteLine($"prerequisite-projection-collection-coverage kinds={expectedKinds.Length} "
            + $"nonempty={graph.Values.Count(item => item.Values.Length > 0)} empty={graph.Values.Count(item => item.Values.Length == 0)}");
    }

    private static void AssertProjectionCollectionsDetached(Dictionary<string, ProjectionCollection> left,
        Dictionary<string, ProjectionCollection> right)
    {
        CollectionAssert.AreEquivalent(left.Keys.ToArray(), right.Keys.ToArray());
        foreach (var (path, item) in left)
        {
            Assert.AreEqual(item.Values.Length, right[path].Values.Length, path);
            // Array.Empty may be shared: zero-length arrays cannot be poisoned.
            if (item.Values.Length > 0) Assert.AreNotSame(item.Values, right[path].Values, path);
        }
    }

    private static void PoisonProjectionCollections(Dictionary<string, ProjectionCollection> graph)
    {
        int poisoned = 0;
        foreach (var item in graph.Values)
        {
            if (item.Values.Length == 0) continue;
            item.Values.SetValue(item.Values is string[] ? "caller-poison" : null, 0);
            poisoned++;
        }
        Assert.IsTrue(poisoned > 0);
    }

    [TestMethod]
    public void Creation_source_context_captures_and_parses_once_but_revalidates_content_bytes()
    {
        string coreRoot = FindCoreRoot();
        var overlays = new FileSystemContentOverlayCatalogService(coreRoot, coreRoot, null);
        var resolver = new FileSystemCharacterSourceDataResolver(overlays);
        ICharacterSourceDataContext context = resolver.TryCreateContext(CharacterXml())!;

        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryResolveCreationSourceProfile(out _));
        Assert.IsTrue(context.TryResolveCreationMetatypeCatalog(
            out CharacterCreationMetatypeCatalogAuthority metatypes));
        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
            out CharacterCreationPrerequisiteAuthority prerequisite));
        Assert.IsTrue(context.TryResolveCreationQualitiesAuthority(
            out CharacterCreationQualitiesAuthority qualities));
        Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(
            out CharacterCreationMagicResonanceAuthority magic));

        FileSystemCharacterSourceDataResolver.SourceInputSnapshotDiagnostics diagnostics =
            resolver.LastSourceInputSnapshotDiagnostics!;
        Assert.IsNotNull(diagnostics);
        Assert.IsTrue(metatypes.IsAuthoritative, string.Join(",", metatypes.Blockers));
        Assert.IsTrue(prerequisite.IsAuthoritative, string.Join(",", prerequisite.Blockers));
        Assert.IsTrue(qualities.IsAuthoritative, string.Join(",", qualities.Blockers));
        Assert.IsFalse(string.IsNullOrWhiteSpace(magic.Schema));
        Assert.IsTrue(diagnostics.PhysicalReadCount > 0);
        Assert.IsTrue(diagnostics.PhysicalXmlParseCount > 0);
        Assert.IsTrue(diagnostics.CacheHitCount > 0);
        // statx ctime is a timestamp, not a collision-free write generation.
        // Unchanged metadata must never exempt source bytes from validation.
        Assert.IsTrue(diagnostics.ValidationReadCount > 0);
        Assert.IsTrue(diagnostics.ValidationBytesRead > 0L);
        Assert.IsTrue(
            diagnostics.PhysicalReadsByPath.Values.All(count => count == 1),
            string.Join(",", diagnostics.PhysicalReadsByPath.Select(pair => $"{pair.Key}={pair.Value}")));
        Assert.IsTrue(
            diagnostics.PhysicalXmlParsesByPath.Values.All(count => count == 1),
            string.Join(",", diagnostics.PhysicalXmlParsesByPath.Select(pair => $"{pair.Key}={pair.Value}")));
        Assert.IsTrue(
            diagnostics.PhysicalReadsByPath.Keys.Any(path =>
                string.Equals(Path.GetFileName(path), "priorities.xml", StringComparison.Ordinal)));
        Assert.IsTrue(
            diagnostics.PhysicalReadsByPath.Keys.Any(path =>
                string.Equals(Path.GetFileName(path), "metatypes.xml", StringComparison.Ordinal)));
        Assert.IsTrue(
            diagnostics.PhysicalReadsByPath.Keys.Any(path =>
                string.Equals(Path.GetFileName(path), "qualities.xml", StringComparison.Ordinal)));
        Console.WriteLine(
            $"creation-source-input-snapshot reads={diagnostics.PhysicalReadCount} "
            + $"parses={diagnostics.PhysicalXmlParseCount} hits={diagnostics.CacheHitCount} "
            + $"validationReads={diagnostics.ValidationReadCount} "
            + $"directoryValidations={diagnostics.DirectoryValidationCount} "
            + $"elapsedMs={diagnostics.Elapsed.TotalMilliseconds:F3}");
    }

    [TestMethod]
    public void Operation_scope_reuses_exact_XML_but_keeps_actual_validation_and_full_source_queries()
    {
        string coreRoot = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(coreRoot, coreRoot, null));
        using var scope = resolver.CreateOperationScope();
        string xml = CharacterXml();
        var first = scope.TryCreateContext(xml);
        Assert.IsNotNull(first);
        Assert.IsTrue(first.TryResolveCreationPrerequisiteAuthority(out var before));
        Assert.IsTrue(before.IsAuthoritative, string.Join(",", before.Blockers));
        Assert.IsTrue(first.TryResolveCreationMetatypeCatalog(out _));
        Assert.IsTrue(first.TryResolveCreationQualitiesAuthority(out _));
        Assert.IsTrue(first.TryResolveCreationMagicResonanceAuthority(out _));
        Assert.IsTrue(first.TryResolveCreationSkillsAuthority(out _));
        Assert.IsTrue(first.TryResolveCreationResourcesAuthority(out _));
        Assert.IsTrue(first.TryResolveCreationGearAuthority(out _));
        var captured = resolver.LastSourceInputSnapshotDiagnostics!;

        Assert.AreSame(first, scope.TryCreateContext(new string(xml.ToCharArray())));
        Assert.IsTrue(first.TryResolveCreationPrerequisiteAuthority(out var after));
        Assert.AreEqual(before.AuthorityDigest, after.AuthorityDigest);
        var reused = resolver.LastSourceInputSnapshotDiagnostics!;
        Assert.AreEqual(captured.PhysicalReadCount, reused.PhysicalReadCount);
        Assert.AreEqual(captured.PhysicalXmlParseCount, reused.PhysicalXmlParseCount);
        Assert.IsTrue(reused.PhysicalReadsByPath.Values.All(count => count == 1));
        Assert.IsTrue(reused.PhysicalXmlParsesByPath.Values.All(count => count == 1));
        Assert.IsTrue(reused.ValidationReadCount > captured.ValidationReadCount);
        Assert.IsTrue(reused.ValidationBytesRead > captured.ValidationBytesRead);

        // No normalization/digest-only matching, and no source object retained
        // across a new operation even when the character bytes are identical.
        var changed = scope.TryCreateContext(CharacterXml("<created>True</created>"));
        Assert.IsNotNull(changed);
        Assert.AreNotSame(first, changed);
        var whitespaceOnly = scope.TryCreateContext(xml + "\n");
        Assert.IsNotNull(whitespaceOnly);
        Assert.AreNotSame(first, whitespaceOnly, "Even semantically equal XML has distinct exact-byte provenance.");
        Assert.AreSame(first, scope.TryCreateContext(xml));
        using var next = resolver.CreateOperationScope();
        var separate = next.TryCreateContext(xml);
        Assert.IsNotNull(separate);
        Assert.AreNotSame(first, separate);
        Assert.IsTrue(separate.TryResolveCreationPrerequisiteAuthority(out var newAuthority));
        Assert.AreEqual(before.AuthorityDigest, newAuthority.AuthorityDigest);
        scope.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => scope.TryCreateContext(xml));
        Assert.AreSame(separate, next.TryCreateContext(xml));
    }

    [TestMethod]
    [DataRow("restored-time")]
    [DataRow("weak-identity")]
    [DataRow("atomic-replacement")]
    public void Operation_scope_rejects_observed_byte_drift_and_does_not_revive_on_ABA(string change)
    {
        string root = CreateOperationSourceFixture();
        try
        {
            string path = Path.Combine(root, "data", "priorities.xml");
            string original = File.ReadAllText(path);
            DateTime originalTime = File.GetLastWriteTimeUtc(path);
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), null,
                useStrongChangeIdentity: change != "weak-identity");
            using var scope = resolver.CreateOperationScope();
            var context = scope.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var before));
            Assert.IsTrue(before.IsAuthoritative, string.Join(",", before.Blockers));
            var captured = resolver.LastSourceInputSnapshotDiagnostics!;
            string replacement = original.Replace("<attributes>24</attributes>",
                "<attributes>23</attributes>", StringComparison.Ordinal);
            Assert.AreNotEqual(original, replacement);
            Assert.AreEqual(original.Length, replacement.Length);
            string target = change == "atomic-replacement" ? Path.Combine(root, "replacement.xml") : path;
            File.WriteAllText(target, replacement);
            File.SetLastWriteTimeUtc(target, originalTime);
            if (target != path) File.Move(target, path, overwrite: true);

            Assert.IsNull(scope.TryCreateContext(CharacterXml()));
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
            Assert.AreEqual(captured.PhysicalReadCount,
                resolver.LastSourceInputSnapshotDiagnostics.PhysicalReadCount);
            if (change == "weak-identity")
                Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount
                    > captured.ValidationReadCount);
            Assert.IsTrue(!context.TryResolveCreationPrerequisiteAuthority(out var stale) || !stale.IsAuthoritative);

            using (var next = resolver.CreateOperationScope())
            {
                var fresh = next.TryCreateContext(CharacterXml());
                Assert.IsNotNull(fresh);
                Assert.IsTrue(fresh.TryResolveCreationPrerequisiteAuthority(out var changed));
                Assert.IsTrue(changed.IsAuthoritative, string.Join(",", changed.Blockers));
                Assert.AreNotEqual(before.AuthorityDigest, changed.AuthorityDigest);
            }
            File.WriteAllText(path, original);
            File.SetLastWriteTimeUtc(path, originalTime);
            Assert.IsNull(scope.TryCreateContext(CharacterXml()), "Observed drift is sticky within the operation.");
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Operation_scope_rejects_new_catalog_root_and_poisoned_entry_survives_catalog_ABA()
    {
        string root = CreateOperationSourceFixture();
        string overlayRoot = CreateTempDirectory();
        try
        {
            string data = Path.Combine(overlayRoot, "data");
            Directory.CreateDirectory(data);
            string original = File.ReadAllText(Path.Combine(root, "data", "priorities.xml"));
            File.WriteAllText(Path.Combine(data, "priorities.xml"), original.Replace(
                "<attributes>24</attributes>", "<attributes>23</attributes>", StringComparison.Ordinal));
            var packs = new List<ContentOverlayPack>();
            var resolver = new FileSystemCharacterSourceDataResolver(new MutableContentOverlayCatalogService(
                Path.Combine(root, "data"), Path.Combine(root, "lang"), packs));
            using var scope = resolver.CreateOperationScope();
            var first = scope.TryCreateContext(CharacterXml());
            Assert.IsNotNull(first);
            Assert.IsTrue(first.TryResolveCreationPrerequisiteAuthority(out var before));
            Assert.IsTrue(before.IsAuthoritative);
            packs.Add(new("late", "Late replacement", overlayRoot, data,
                Path.Combine(overlayRoot, "lang"), 100, true, ContentOverlayModes.ReplaceFile, string.Empty));

            Assert.IsNull(scope.TryCreateContext(CharacterXml()));
            CollectionAssert.Contains(resolver.LastSourceInputSnapshotDiagnostics!.DriftedPaths.ToList(),
                "content-overlay-catalog");
            Assert.IsFalse(first.TryResolveCreationSourceProfile(out _));
            using (var next = resolver.CreateOperationScope())
            {
                var fresh = next.TryCreateContext(CharacterXml());
                Assert.IsNotNull(fresh);
                Assert.IsTrue(fresh.TryResolveCreationPrerequisiteAuthority(out var after));
                Assert.IsTrue(after.IsAuthoritative, string.Join(",", after.Blockers));
                Assert.AreNotEqual(before.AuthorityDigest, after.AuthorityDigest);
            }
            packs.Clear();
            Assert.IsNull(scope.TryCreateContext(CharacterXml()));
        }
        finally { DeleteTempDirectory(overlayRoot); DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("order")]
    [DataRow("enabled")]
    [DataRow("metadata")]
    [DataRow("root-path")]
    public void Operation_scope_rejects_catalog_only_changes_even_with_identical_source_bytes(string change)
    {
        string root = CreateOperationSourceFixture();
        string overlayRoot = CreateTempDirectory();
        try
        {
            string data = Path.Combine(overlayRoot, "data");
            Directory.CreateDirectory(data);
            var firstPack = new ContentOverlayPack("first", "First", overlayRoot, data,
                Path.Combine(overlayRoot, "lang"), 1, true, ContentOverlayModes.ReplaceFile, "Original");
            var secondPack = firstPack with { Id = "second", Priority = 2 };
            var packs = new List<ContentOverlayPack> { firstPack, secondPack };
            var resolver = new FileSystemCharacterSourceDataResolver(new MutableContentOverlayCatalogService(
                Path.Combine(root, "data"), Path.Combine(root, "lang"), packs));
            using var scope = resolver.CreateOperationScope();
            var context = scope.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var before));
            Assert.IsTrue(before.IsAuthoritative);
            int captures = resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount;
            if (change == "order") packs.Reverse();
            else packs[0] = change switch
            {
                "enabled" => firstPack with { Enabled = false },
                "metadata" => firstPack with { Description = "Changed" },
                "root-path" => firstPack with { RootPath = Path.Combine(overlayRoot, "new-root") },
                _ => throw new AssertFailedException("Unknown mutation.")
            };
            Assert.IsNull(scope.TryCreateContext(CharacterXml()));
            Assert.AreEqual(captures, resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount);
            CollectionAssert.Contains(resolver.LastSourceInputSnapshotDiagnostics.DriftedPaths.ToList(),
                "content-overlay-catalog");
            packs.Clear();
            packs.Add(firstPack);
            packs.Add(secondPack);
            Assert.IsNull(scope.TryCreateContext(CharacterXml()));
            Assert.IsFalse(context.TryResolveCreationSourceProfile(out _));
        }
        finally { DeleteTempDirectory(overlayRoot); DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Operation_scope_rejects_same_byte_symlink_retarget()
    {
        if (OperatingSystem.IsWindows()) return; // Same convention as the existing source symlink tests.
        string root = CreateOperationSourceFixture();
        try
        {
            string path = Path.Combine(root, "data", "priorities.xml");
            string firstTarget = Path.Combine(root, "first.xml");
            string secondTarget = Path.Combine(root, "second.xml");
            File.Move(path, firstTarget);
            File.Copy(firstTarget, secondTarget);
            File.SetLastWriteTimeUtc(secondTarget, File.GetLastWriteTimeUtc(firstTarget));
            CollectionAssert.AreEqual(File.ReadAllBytes(firstTarget), File.ReadAllBytes(secondTarget));
            File.CreateSymbolicLink(path, firstTarget);
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            using var scope = resolver.CreateOperationScope();
            var context = scope.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var before));
            Assert.IsTrue(before.IsAuthoritative);
            File.Delete(path);
            File.CreateSymbolicLink(path, secondTarget);
            Assert.IsNull(scope.TryCreateContext(CharacterXml()));
            CollectionAssert.Contains(resolver.LastSourceInputSnapshotDiagnostics!.DriftedPaths.ToList(), path);
            File.Delete(path);
            File.CreateSymbolicLink(path, firstTarget);
            Assert.IsNull(scope.TryCreateContext(CharacterXml()));
            using var next = resolver.CreateOperationScope();
            var fresh = next.TryCreateContext(CharacterXml());
            Assert.IsNotNull(fresh);
            Assert.IsTrue(fresh.TryResolveCreationPrerequisiteAuthority(out var after));
            Assert.IsTrue(after.IsAuthoritative);
            Assert.AreEqual(before.AuthorityDigest, after.AuthorityDigest);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Operation_scope_rejects_new_overlay_membership_and_previously_absent_file(bool replaceFile)
    {
        string root = CreateOperationSourceFixture();
        string overlayRoot = CreateTempDirectory();
        try
        {
            string data = Path.Combine(overlayRoot, "data");
            Directory.CreateDirectory(data);
            var packs = new[] { new ContentOverlayPack("pack", "Pack", overlayRoot, data,
                Path.Combine(overlayRoot, "lang"), 1, true,
                replaceFile ? ContentOverlayModes.ReplaceFile : ContentOverlayModes.MergeCatalog, string.Empty) };
            var resolver = new FileSystemCharacterSourceDataResolver(new MutableContentOverlayCatalogService(
                Path.Combine(root, "data"), Path.Combine(root, "lang"), packs));
            using var scope = resolver.CreateOperationScope();
            var first = scope.TryCreateContext(CharacterXml());
            Assert.IsNotNull(first);
            Assert.IsTrue(first.TryResolveCreationPrerequisiteAuthority(out var before));
            Assert.IsTrue(before.IsAuthoritative);
            string added = Path.Combine(data, replaceFile ? "priorities.xml" : "priorities.fragment.xml");
            File.WriteAllText(added, replaceFile
                ? File.ReadAllText(Path.Combine(root, "data", "priorities.xml"))
                : "<chummer><priorities /></chummer>");
            Assert.IsNull(scope.TryCreateContext(CharacterXml()));
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
            Assert.IsFalse(resolver.LastSourceInputSnapshotDiagnostics.PhysicalReadsByPath.ContainsKey(added));
            File.Delete(added);
            Assert.IsNull(scope.TryCreateContext(CharacterXml()));
        }
        finally { DeleteTempDirectory(overlayRoot); DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Operation_scope_rejects_new_selected_custom_directory_membership()
    {
        string root = CreateTempDirectory();
        try
        {
            const string customId = "4b3a4c48-d2af-4e46-9d27-9f06eab83c0c";
            WriteBaseContent(root,
                $"<customdatadirectoryname><directoryname>{customId}&gt;1.0</directoryname>"
                + "<order>0</order><enabled>True</enabled></customdatadirectoryname>",
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable><sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            string v2 = Path.Combine(root, "customdata", "Rules v2");
            Directory.CreateDirectory(v2);
            File.WriteAllText(Path.Combine(v2, "manifest.xml"),
                $"<manifest><guid>{customId}</guid><version>2.0.0</version></manifest>");
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            using var scope = resolver.CreateOperationScope();
            string xml = CharacterXml("<customdatadirectorynames><directoryname>Rules v2</directoryname>"
                + "</customdatadirectorynames>");
            var first = scope.TryCreateContext(xml);
            Assert.IsNotNull(first);
            Assert.IsTrue(first.TryResolveCreationSourceProfile(out _));
            string v3 = Path.Combine(root, "customdata", "Rules v3");
            Directory.CreateDirectory(v3);
            File.WriteAllText(Path.Combine(v3, "manifest.xml"),
                $"<manifest><guid>{customId}</guid><version>3.0.0</version></manifest>");
            Assert.IsNull(scope.TryCreateContext(xml));
            Assert.IsFalse(first.TryResolveCreationSourceProfile(out _));
            Directory.Delete(v3, recursive: true);
            Assert.IsNull(scope.TryCreateContext(xml));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Operation_scope_does_not_memoize_initial_null_or_catalog_exception()
    {
        string root = CreateTempDirectory();
        try
        {
            var catalogs = new OperationCatalog(new FileSystemContentOverlayCatalogService(root, root, null));
            var resolver = new FileSystemCharacterSourceDataResolver(catalogs);
            using var scope = resolver.CreateOperationScope();
            Assert.IsNull(scope.TryCreateContext(CharacterXml()));
            WriteOperationSourceFixture(root);
            catalogs.ThrowNext = true;
            Assert.IsNull(scope.TryCreateContext(CharacterXml()));
            var first = scope.TryCreateContext(CharacterXml());
            Assert.IsNotNull(first);
            Assert.IsTrue(first.TryResolveCreationPrerequisiteAuthority(out var authority));
            Assert.IsTrue(authority.IsAuthoritative);
            // Transient catalog unavailability is not observed catalog drift.
            // A retry must acquire a fresh catalog and validate all live bytes.
            catalogs.ThrowNext = true;
            Assert.IsNull(scope.TryCreateContext(CharacterXml()));
            Assert.AreSame(first, scope.TryCreateContext(CharacterXml()));
            Assert.AreEqual(5, catalogs.Calls);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public async Task Operation_scopes_do_not_share_contexts_between_parallel_operations()
    {
        string root = CreateOperationSourceFixture();
        try
        {
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            using var first = resolver.CreateOperationScope();
            using var second = resolver.CreateOperationScope();
            var contexts = await Task.WhenAll(Task.Run(() => first.TryCreateContext(CharacterXml())),
                Task.Run(() => second.TryCreateContext(CharacterXml())));
            Assert.IsNotNull(contexts[0]);
            Assert.IsNotNull(contexts[1]);
            Assert.AreNotSame(contexts[0], contexts[1]);
            Assert.IsTrue(contexts[0]!.TryResolveCreationPrerequisiteAuthority(out var a));
            Assert.IsTrue(contexts[1]!.TryResolveCreationPrerequisiteAuthority(out var b));
            Assert.IsTrue(a.IsAuthoritative);
            Assert.AreEqual(a.AuthorityDigest, b.AuthorityDigest);
            Assert.AreSame(contexts[0], first.TryCreateContext(CharacterXml()));
            Assert.AreSame(contexts[1], second.TryCreateContext(CharacterXml()));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("catalog")]
    [DataRow("source-bytes")]
    public void Operation_scope_reentrant_disposal_cannot_return_or_restore_a_context(string boundary)
    {
        string root = CreateOperationSourceFixture();
        ICharacterSourceDataResolverOperationScope? scope = null;
        try
        {
            int disposals = 0;
            void DisposeFromCallback()
            {
                if (disposals != 0) return;
                disposals++;
                Assert.IsNotNull(scope);
                scope.Dispose();
            }
            var catalogs = new OperationCatalog(new FileSystemContentOverlayCatalogService(root, root, null));
            if (boundary == "catalog") catalogs.OnGetCatalog = DisposeFromCallback;
            var resolver = new FileSystemCharacterSourceDataResolver(catalogs,
                _ => { if (boundary == "source-bytes") DisposeFromCallback(); });
            scope = resolver.CreateOperationScope();
            Assert.ThrowsExactly<ObjectDisposedException>(() => scope.TryCreateContext(CharacterXml()));
            Assert.AreEqual(1, disposals, "The intended reentrant callback must execute.");
            int catalogCalls = catalogs.Calls;
            Assert.ThrowsExactly<ObjectDisposedException>(() => scope.TryCreateContext(CharacterXml()));
            Assert.AreEqual(catalogCalls, catalogs.Calls, "Closed scopes reject before fresh source access.");
            Assert.AreEqual(1, disposals);
        }
        finally { scope?.Dispose(); DeleteTempDirectory(root); }
    }

    [TestMethod]
    public async Task Admission220_read_scope_revalidates_across_await_without_rebuilding_private_projections()
    {
        string coreRoot = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(coreRoot, coreRoot, null));
        using var scope = resolver.CreateValidatedReadScope();
        string xml = CharacterXml();
        var first = scope.TryCreateContext(xml);
        Assert.IsNotNull(first);
        Assert.IsTrue(first.TryResolveCreationPrerequisiteAuthority(out var before));
        Assert.IsTrue(before.IsAuthoritative, string.Join(",", before.Blockers));
        Assert.IsTrue(first.TryResolveCreationMetatypeCatalog(out _));
        Assert.IsTrue(first.TryResolveCreationQualitiesAuthority(out _));
        Assert.IsTrue(first.TryResolveCreationMagicResonanceAuthority(out _));
        Assert.IsTrue(first.TryResolveCreationSkillsAuthority(out _));
        Assert.IsTrue(first.TryResolveCreationResourcesAuthority(out _));
        Assert.IsTrue(first.TryResolveCreationGearAuthority(out _));
        string expected = System.Text.Json.JsonSerializer.Serialize(before);
        // A caller cannot corrupt the private projection reused by later reads.
        ((string[])before.PriorityArray)[0] = "caller-mutation";
        var captured = resolver.LastSourceInputSnapshotDiagnostics!;

        await Task.Yield();
        var current = scope.TryCreateContext(new string(xml.ToCharArray()));
        Assert.AreSame(first, current);
        Assert.IsTrue(current!.TryResolveCreationPrerequisiteAuthority(out var after));
        Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(after));
        var reused = resolver.LastSourceInputSnapshotDiagnostics!;
        Assert.AreEqual(captured.PhysicalReadCount, reused.PhysicalReadCount);
        Assert.AreEqual(captured.PhysicalXmlParseCount, reused.PhysicalXmlParseCount);
        Assert.AreEqual(captured.PrerequisiteProjectionCount, reused.PrerequisiteProjectionCount);
        Assert.IsTrue(reused.ValidationReadCount > captured.ValidationReadCount);
        Assert.IsTrue(reused.ValidationBytesRead > captured.ValidationBytesRead);
        // This base-only catalog reads named files, not overlay inventories.
        // The overlay fixture below proves live directory revalidation.
        Assert.AreEqual(0, captured.DirectoryValidationCount);
        Assert.AreEqual(captured.DirectoryValidationCount, reused.DirectoryValidationCount);

        using var next = resolver.CreateValidatedReadScope();
        Assert.AreNotSame(first, next.TryCreateContext(xml));
        scope.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => scope.TryCreateContext(xml));
        Assert.IsNotNull(next.TryCreateContext(xml));
    }

    [TestMethod]
    [DataRow("source")]
    [DataRow("profile")]
    [DataRow("delete")]
    public async Task Admission220_read_scope_rejects_post_await_byte_changes_and_observed_ABA(string change)
    {
        string root = CreateOperationSourceFixture();
        try
        {
            string path = Path.Combine(root, "data", change == "profile" ? "settings.xml" : "priorities.xml");
            byte[] original = File.ReadAllBytes(path);
            DateTime time = File.GetLastWriteTimeUtc(path);
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), null, useStrongChangeIdentity: false);
            using var scope = resolver.CreateValidatedReadScope();
            var first = scope.TryCreateContext(CharacterXml());
            Assert.IsNotNull(first);
            Assert.IsTrue(first.TryResolveCreationPrerequisiteAuthority(out var before));
            Assert.IsTrue(before.IsAuthoritative);
            await Task.Yield();
            if (change == "delete") File.Delete(path);
            else
            {
                string text = System.Text.Encoding.UTF8.GetString(original);
                string replacement = change == "profile"
                    ? text.Replace("<buildpoints>25</buildpoints>", "<buildpoints>26</buildpoints>", StringComparison.Ordinal)
                    : text.Replace("<attributes>24</attributes>", "<attributes>23</attributes>", StringComparison.Ordinal);
                Assert.AreNotEqual(text, replacement);
                File.WriteAllText(path, replacement);
                Assert.AreEqual(original.Length, File.ReadAllBytes(path).Length);
                File.SetLastWriteTimeUtc(path, time);
            }
            Assert.IsNull(scope.TryCreateContext(CharacterXml()));
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
            Assert.IsFalse(first.TryResolveCreationSourceProfile(out _));
            File.WriteAllBytes(path, original);
            File.SetLastWriteTimeUtc(path, time);
            await Task.Yield();
            Assert.IsNull(scope.TryCreateContext(CharacterXml()));
            using var fresh = resolver.CreateValidatedReadScope();
            Assert.IsNotNull(fresh.TryCreateContext(CharacterXml()));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Admission220_read_scope_rejects_post_await_catalog_or_membership_changes(bool membership)
    {
        string root = CreateOperationSourceFixture();
        string overlayRoot = CreateTempDirectory();
        try
        {
            string data = Path.Combine(overlayRoot, "data");
            Directory.CreateDirectory(data);
            var packs = new List<ContentOverlayPack> { new("pack", "Pack", overlayRoot, data,
                Path.Combine(overlayRoot, "lang"), 1, true, ContentOverlayModes.MergeCatalog, string.Empty) };
            var resolver = new FileSystemCharacterSourceDataResolver(new MutableContentOverlayCatalogService(
                Path.Combine(root, "data"), Path.Combine(root, "lang"), packs));
            using var scope = resolver.CreateValidatedReadScope();
            var first = scope.TryCreateContext(CharacterXml());
            Assert.IsNotNull(first);
            Assert.IsTrue(first.TryResolveCreationPrerequisiteAuthority(out var before));
            Assert.IsTrue(before.IsAuthoritative);
            var original = packs[0];
            string added = Path.Combine(data, "priorities.fragment.xml");
            int validatedDirectories = resolver.LastSourceInputSnapshotDiagnostics!.DirectoryValidationCount;
            await Task.Yield();
            Assert.AreSame(first, scope.TryCreateContext(CharacterXml()));
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.DirectoryValidationCount > validatedDirectories);
            if (membership) File.WriteAllText(added, "<chummer><priorities /></chummer>");
            else packs[0] = original with { Description = "changed catalog" };
            Assert.IsNull(scope.TryCreateContext(CharacterXml()));
            if (membership) File.Delete(added);
            else packs[0] = original;
            await Task.Yield();
            Assert.IsNull(scope.TryCreateContext(CharacterXml()));
        }
        finally { DeleteTempDirectory(overlayRoot); DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Career_gear_catalog_bounds_live_file_scans_across_ammunition_lookups()
    {
        int single = ReadCareerGearCatalog(1, changeSource: false);
        int many = ReadCareerGearCatalog(24, changeSource: false);
        Assert.IsTrue(single > 0);
        Assert.AreEqual(single, many, "Each ammunition row must still resolve its weapons without rescanning all input files.");
    }

    [TestMethod]
    public void Career_gear_catalog_refuses_changed_bytes_at_synchronous_exit()
        => ReadCareerGearCatalog(2, changeSource: true);

    private static int ReadCareerGearCatalog(int ammunitionCount, bool changeSource)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteLoadout6031Fixture(root);
            string path = Path.Combine(root, "data", "gear.xml");
            string gear = "<chummer><gears>"
                + "<gear><id>785e7b5d-b7a5-413f-9113-b833f098be97</id><name>Tool</name><category>Tools</category>"
                + "<rating>6</rating><cost>100</cost><avail>0</avail><source>SR5</source><page>1</page></gear>"
                + string.Concat(Enumerable.Range(1, ammunitionCount).Select(index =>
                    $"<gear><id>00d7430a-a873-488c-be05-{index:x12}</id><name>Ammo {index}</name><category>Ammunition</category>"
                    + "<rating>0</rating><source>SR5</source><page>434</page><avail>2R</avail><cost>20</cost>"
                    + "<costfor>10</costfor><ammoforweapontype>gun</ammoforweapontype></gear>"))
                + "</gears></chummer>";
            File.WriteAllText(path, gear);
            var overlays = new OperationCatalog(new FileSystemContentOverlayCatalogService(root, root, null));
            var resolver = new FileSystemCharacterSourceDataResolver(overlays);
            bool changed = false;
            overlays.OnGetCatalog = () =>
            {
                if (!changeSource || changed || resolver.LastSourceInputSnapshotDiagnostics?.PhysicalReadsByPath.ContainsKey(path) != true)
                    return;
                var stamp = File.GetLastWriteTimeUtc(path);
                File.WriteAllText(path, gear.Replace("<cost>100", "<cost>101", StringComparison.Ordinal));
                File.SetLastWriteTimeUtc(path, stamp);
                changed = true;
            };
            var owners = new LocalOwnerContextAccessor();
            var store = new FileWorkspaceStore(Path.Combine(root, "workspace"));
            string xml = CharacterXml("<created>True</created><nuyen>1000</nuyen>");
            var created = store.CreateWorkspaceDocument(new WorkspaceDocument(xml, "sr5"));
            Assert.IsTrue(created.Success, created.Error);
            var id = created.Entry!.Value.Id;
            // Catalog reads require a saved Career revision. Creation alone leaves revision 1 dirty.
            var checkpoint = store.SaveCheckpoint(id, 1);
            Assert.IsTrue(checkpoint.Success, checkpoint.Error);
            var purchases = new WorkspaceCharacterCareerGearPurchaseService(store, resolver, owners);
            var result = purchases.QueryCatalog(owners.Current, new(id, 1));
            var diagnostics = resolver.LastSourceInputSnapshotDiagnostics!;
            Assert.AreEqual(changeSource, changed);
            if (changeSource)
            {
                Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Unavailable, result.Outcome);
                Assert.IsNull(result.Catalog);
                Assert.IsTrue(diagnostics.SourceDriftDetected);
            }
            else
            {
                Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Available, result.Outcome, string.Join(",", result.Blockers));
                Assert.HasCount(ammunitionCount + 1, result.Catalog!.Rows);
                Assert.IsNotNull(result.Catalog.Rows.Single(row => row.Name == "Tool").Selection);
                Assert.IsTrue(diagnostics.PhysicalReadsByPath.ContainsKey(Path.Combine(root, "data", "weapons.xml")));
                foreach (var row in result.Catalog.Rows.Where(row => row.Name != "Tool"))
                {
                    Assert.IsNotNull(row.Selection, string.Join(",", row.Blockers));
                    Assert.IsNotNull(row.AmmunitionChoices);
                    Assert.AreEqual("Heavy Pistols", row.AmmunitionChoices.Single().WeaponCategory);
                }
            }
            var reopened = new FileWorkspaceStore(Path.Combine(root, "workspace")).Get(id).Value!;
            Assert.AreEqual(1L, reopened.ContentRevision);
            Assert.AreEqual(1L, reopened.SavedRevision);
            Assert.AreEqual(xml, reopened.Document.Content);
            return diagnostics.ValidationReadCount;
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Synchronous_read_operation_bounds_scans_but_preserves_explicit_nested_admission()
    {
        string root = CreateOperationSourceFixture();
        try
        {
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            using var reads = resolver.CreateValidatedReadScope();
            ICharacterSourceDataResolverOperationScopeFactory factory = reads;
            var context = reads.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var authority));
            Assert.IsTrue(authority.IsAuthoritative);
            string expected = System.Text.Json.JsonSerializer.Serialize(authority);
            ((string[])authority.PriorityArray)[0] = "caller-mutation";
            var before = resolver.LastSourceInputSnapshotDiagnostics!;

            using (var operation = factory.CreateOperationScope())
            {
                Assert.AreSame(context, operation.TryCreateContext(CharacterXml()));
                Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount > before.ValidationReadCount);
                var admitted = resolver.LastSourceInputSnapshotDiagnostics!;
                for (int index = 0; index < 20; index++)
                {
                    Assert.IsTrue(context.TryResolveMaxNuyenDecimals(out _));
                    Assert.IsTrue(context.TryResolveCreationSourceProfile(out _));
                }
                Assert.AreEqual(admitted.ValidationReadCount, resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount);
                Assert.AreEqual(admitted.DirectoryValidationCount, resolver.LastSourceInputSnapshotDiagnostics.DirectoryValidationCount);
                Assert.AreSame(context, operation.TryCreateContext(CharacterXml()));
                Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > admitted.ValidationReadCount,
                    "Explicit nested context requests still validate live bytes.");
                int validations = resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount;
                Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var detached));
                Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(detached));
                Assert.AreEqual(validations, resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount,
                    "Cached projection reads use the admitted operation's entry/exit fences without rescanning.");
                before = resolver.LastSourceInputSnapshotDiagnostics;
            }
            var exited = resolver.LastSourceInputSnapshotDiagnostics!;
            Assert.IsTrue(exited.ValidationReadCount > before.ValidationReadCount);
            Assert.AreEqual(before.PhysicalReadCount, exited.PhysicalReadCount);
            Assert.AreEqual(before.PhysicalXmlParseCount, exited.PhysicalXmlParseCount);
            Assert.AreEqual(before.PrerequisiteProjectionCount, exited.PrerequisiteProjectionCount);
            Assert.IsTrue(context.TryResolveMaxNuyenDecimals(out _));
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount > exited.ValidationReadCount,
                "Disposal restores ordinary per-method validation.");
            int outsideValidations = resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount;
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var outside));
            Assert.AreEqual(expected, System.Text.Json.JsonSerializer.Serialize(outside));
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > outsideValidations,
                "Cached projection reuse outside the operation still validates live bytes.");
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(false, true)]
    public void Synchronous_read_operation_rejects_same_length_restored_mtime_bytes_before_return(
        bool strongIdentity, bool firstObservedDuringOperation)
    {
        string root = CreateOperationSourceFixture();
        try
        {
            string path = Path.Combine(root, "data", firstObservedDuringOperation ? "cyberware.xml" : "priorities.xml");
            string original = File.ReadAllText(path);
            DateTime time = File.GetLastWriteTimeUtc(path);
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), null, strongIdentity);
            using var reads = resolver.CreateValidatedReadScope();
            Assert.IsNotNull(reads.TryCreateContext(CharacterXml()));
            ICharacterSourceDataResolverOperationScope? operation = null;
            bool Evaluate()
            {
                using (operation = reads.CreateOperationScope())
                {
                    var context = operation.TryCreateContext(CharacterXml());
                    Assert.IsNotNull(context);
                    if (firstObservedDuringOperation)
                    {
                        Assert.IsFalse(resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadsByPath.ContainsKey(path));
                        Assert.IsTrue(context.TryResolveCyberwareGradeDeviceRating("Standard", "Cyberware", out _));
                        Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.PhysicalReadsByPath.ContainsKey(path));
                    }
                    string changed = firstObservedDuringOperation
                        ? original.Replace("<devicerating>4</devicerating>", "<devicerating>5</devicerating>", StringComparison.Ordinal)
                        : original.Replace("<attributes>24</attributes>", "<attributes>23</attributes>", StringComparison.Ordinal);
                    Assert.AreNotEqual(original, changed);
                    Assert.AreEqual(original.Length, changed.Length);
                    File.WriteAllText(path, changed);
                    File.SetLastWriteTimeUtc(path, time);
                    return context.TryResolveMaxNuyenDecimals(out _);
                }
            }
            Assert.ThrowsExactly<IOException>(() => Evaluate());
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
            operation!.Dispose(); // Exit failure still closes the operation exactly once.
            Assert.ThrowsExactly<ObjectDisposedException>(() => operation.TryCreateContext(CharacterXml()));
            File.WriteAllText(path, original);
            File.SetLastWriteTimeUtc(path, time);
            Assert.IsNull(reads.TryCreateContext(CharacterXml()), "Exit-observed ABA cannot revive retained inputs.");
            using (var rejected = reads.CreateOperationScope())
                Assert.IsNull(rejected.TryCreateContext(CharacterXml()));
            using var fresh = resolver.CreateValidatedReadScope();
            using var next = fresh.CreateOperationScope();
            Assert.IsNotNull(next.TryCreateContext(CharacterXml()));
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Synchronous_read_operation_revalidates_next_entry_and_keeps_explicitly_observed_ABA_poisoned()
    {
        string root = CreateOperationSourceFixture();
        try
        {
            string path = Path.Combine(root, "data", "priorities.xml");
            string original = File.ReadAllText(path);
            DateTime time = File.GetLastWriteTimeUtc(path);
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), null, useStrongChangeIdentity: false);
            using var reads = resolver.CreateValidatedReadScope();
            using (var first = reads.CreateOperationScope())
                Assert.IsNotNull(first.TryCreateContext(CharacterXml()));
            File.WriteAllText(path, original.Replace("<attributes>24</attributes>", "<attributes>23</attributes>", StringComparison.Ordinal));
            File.SetLastWriteTimeUtc(path, time);
            using (var next = reads.CreateOperationScope())
                Assert.IsNull(next.TryCreateContext(CharacterXml()), "A new operation must freshly admit retained bytes.");
            File.WriteAllText(path, original);
            File.SetLastWriteTimeUtc(path, time);
            Assert.IsNull(reads.TryCreateContext(CharacterXml()));

            using var fresh = resolver.CreateValidatedReadScope();
            var operation = fresh.CreateOperationScope();
            try
            {
                var context = operation.TryCreateContext(CharacterXml());
                Assert.IsNotNull(context);
                File.WriteAllText(path, original.Replace("<attributes>24</attributes>", "<attributes>23</attributes>", StringComparison.Ordinal));
                File.SetLastWriteTimeUtc(path, time);
                Assert.IsNull(operation.TryCreateContext(CharacterXml()));
                File.WriteAllText(path, original);
                File.SetLastWriteTimeUtc(path, time);
                Assert.IsNull(operation.TryCreateContext(CharacterXml()));
                Assert.IsFalse(context.TryResolveCreationSourceProfile(out _));
                Assert.ThrowsExactly<IOException>(operation.Dispose);
            }
            finally { operation.Dispose(); }
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("catalog")]
    [DataRow("membership")]
    [DataRow("absent-file")]
    public void Synchronous_read_operation_rejects_catalog_and_membership_drift_at_exit(string change)
    {
        string root = CreateOperationSourceFixture();
        string overlayRoot = CreateTempDirectory();
        try
        {
            string data = Path.Combine(overlayRoot, "data");
            Directory.CreateDirectory(data);
            var packs = new List<ContentOverlayPack> { new("pack", "Pack", overlayRoot, data,
                Path.Combine(overlayRoot, "lang"), 1, true,
                change == "absent-file" ? ContentOverlayModes.ReplaceFile : ContentOverlayModes.MergeCatalog, string.Empty) };
            var resolver = new FileSystemCharacterSourceDataResolver(new MutableContentOverlayCatalogService(
                Path.Combine(root, "data"), Path.Combine(root, "lang"), packs));
            using var reads = resolver.CreateValidatedReadScope();
            var operation = reads.CreateOperationScope();
            try
            {
                var context = operation.TryCreateContext(CharacterXml());
                Assert.IsNotNull(context);
                Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var authority));
                Assert.IsTrue(authority.IsAuthoritative);
                var pack = packs[0];
                string added = Path.Combine(data, change == "absent-file" ? "priorities.xml" : "priorities.fragment.xml");
                if (change == "catalog") packs[0] = pack with { Description = "changed catalog" };
                else File.WriteAllText(added, change == "absent-file"
                    ? File.ReadAllText(Path.Combine(root, "data", "priorities.xml")) : "<chummer><priorities /></chummer>");
                Assert.ThrowsExactly<IOException>(operation.Dispose);
                Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
                if (change == "catalog") packs[0] = pack;
                else File.Delete(added);
                Assert.IsNull(reads.TryCreateContext(CharacterXml()));
            }
            finally { operation.Dispose(); }
        }
        finally { DeleteTempDirectory(overlayRoot); DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Synchronous_read_operation_restores_outer_scope_after_body_or_exit_exception(bool exitFailure)
    {
        string root = CreateOperationSourceFixture();
        try
        {
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            using var reads = resolver.CreateValidatedReadScope();
            using var outer = reads.CreateOperationScope();
            var context = outer.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);
            var catalogs = new OperationCatalog(new FileSystemContentOverlayCatalogService(root, root, null));
            var otherResolver = new FileSystemCharacterSourceDataResolver(catalogs);
            using var otherReads = otherResolver.CreateValidatedReadScope();
            var otherContext = otherReads.TryCreateContext(CharacterXml());
            Assert.IsNotNull(otherContext);
            int otherValidations = otherResolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;
            Assert.IsTrue(otherContext.TryResolveMaxNuyenDecimals(out _));
            Assert.IsTrue(otherResolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > otherValidations,
                "One owner's ambient operation must not admit another owner's snapshot.");

            Assert.ThrowsExactly<IOException>(() =>
            {
                using var nested = otherReads.CreateOperationScope();
                Assert.AreSame(otherContext, nested.TryCreateContext(CharacterXml()));
                if (exitFailure) catalogs.ThrowNext = true;
                else throw new IOException("Injected evaluation failure.");
            });
            int validations = resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;
            Assert.IsTrue(context.TryResolveMaxNuyenDecimals(out _));
            Assert.AreEqual(validations, resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount,
                "Nested exceptional exit must restore the enclosing operation.");
            otherValidations = otherResolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;
            Assert.IsTrue(otherContext.TryResolveMaxNuyenDecimals(out _));
            Assert.IsTrue(otherResolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > otherValidations);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public async Task Synchronous_read_operation_does_not_flow_to_tasks_or_disable_post_await_admission()
    {
        string root = CreateOperationSourceFixture();
        try
        {
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            using var reads = resolver.CreateValidatedReadScope();
            using (var operation = reads.CreateOperationScope())
            {
                var context = operation.TryCreateContext(CharacterXml());
                Assert.IsNotNull(context);
                int validations = resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;
                Assert.IsTrue(Task.Factory.StartNew(() => context.TryResolveMaxNuyenDecimals(out _),
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).GetAwaiter().GetResult());
                Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validations,
                    "ExecutionContext capture must not inherit synchronous validation admission.");
                validations = resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount;
                Assert.IsTrue(context.TryResolveMaxNuyenDecimals(out _));
                Assert.AreEqual(validations, resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount);
            }
            int exitedValidations = resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;
            await Task.Yield();
            Assert.IsNotNull(reads.TryCreateContext(CharacterXml()));
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > exitedValidations);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Synchronous_read_operation_reentrant_disposal_cannot_restore_admission(bool disposeOwner)
    {
        string root = CreateOperationSourceFixture();
        try
        {
            var catalogs = new OperationCatalog(new FileSystemContentOverlayCatalogService(root, root, null));
            var resolver = new FileSystemCharacterSourceDataResolver(catalogs);
            using var reads = resolver.CreateValidatedReadScope();
            var context = reads.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);
            var operation = reads.CreateOperationScope();
            try
            {
                Assert.AreSame(context, operation.TryCreateContext(CharacterXml()));
                catalogs.OnGetCatalog = () =>
                {
                    catalogs.OnGetCatalog = null;
                    if (disposeOwner) reads.Dispose();
                    else operation.Dispose();
                };
                Assert.ThrowsExactly<ObjectDisposedException>(() => operation.TryCreateContext(CharacterXml()));
                if (disposeOwner) Assert.ThrowsExactly<ObjectDisposedException>(operation.Dispose);
                else operation.Dispose();
                int validations = resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;
                Assert.IsTrue(context.TryResolveMaxNuyenDecimals(out _));
                Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validations);
                Assert.ThrowsExactly<ObjectDisposedException>(() => operation.TryCreateContext(CharacterXml()));
            }
            finally { operation.Dispose(); }
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    public void Synchronous_read_operation_does_not_admit_or_reject_unused_context_inputs()
    {
        string root = CreateOperationSourceFixture();
        try
        {
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null));
            using var reads = resolver.CreateValidatedReadScope();
            var unused = reads.TryCreateContext(CharacterXml());
            Assert.IsNotNull(unused);
            Assert.IsTrue(unused.TryResolveCyberwareGradeDeviceRating("Standard", "Cyberware", out _));
            var selected = reads.TryCreateContext(CharacterXml() + "\n");
            Assert.IsNotNull(selected);
            File.AppendAllText(Path.Combine(root, "data", "cyberware.xml"), "<!-- changed unused source -->");
            using (var operation = reads.CreateOperationScope())
            {
                Assert.AreSame(selected, operation.TryCreateContext(CharacterXml() + "\n"));
                Assert.IsTrue(selected.TryResolveCreationSourceProfile(out _));
                Assert.IsNull(reads.TryCreateContext(CharacterXml()));
            }
            Assert.IsNotNull(reads.TryCreateContext(CharacterXml() + "\n"));
        }
        finally { DeleteTempDirectory(root); }
    }

    private static string CreateOperationSourceFixture()
    {
        string root = CreateTempDirectory();
        WriteOperationSourceFixture(root);
        return root;
    }

    private static void WriteOperationSourceFixture(string root)
    {
        WriteBaseContent(root, string.Empty,
            "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
            + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable><sumtoten>10</sumtoten>");
        WritePriorityFixture(root);
    }

    private sealed class OperationCatalog(IContentOverlayCatalogService inner) : IContentOverlayCatalogService
    {
        public bool ThrowNext { get; set; }
        public Action? OnGetCatalog { get; set; }
        public int Calls { get; private set; }
        public ContentOverlayCatalog GetCatalog()
        {
            Calls++;
            OnGetCatalog?.Invoke();
            if (ThrowNext)
            {
                ThrowNext = false;
                throw new IOException("Injected catalog unavailability.");
            }
            return inner.GetCatalog();
        }
        public IReadOnlyList<string> GetDataDirectories() => inner.GetDataDirectories();
        public IReadOnlyList<string> GetLanguageDirectories() => inner.GetLanguageDirectories();
        public string ResolveDataFile(string fileName) => inner.ResolveDataFile(fileName);
    }

    [TestMethod]
    public void Creation_source_context_freezes_cached_bytes_and_new_context_observes_drift()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            var overlays = new FileSystemContentOverlayCatalogService(root, root, null);
            var resolver = new FileSystemCharacterSourceDataResolver(overlays);
            ICharacterSourceDataContext firstContext = resolver.TryCreateContext(CharacterXml())!;

            Assert.IsTrue(firstContext.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority beforeDrift));
            FileSystemCharacterSourceDataResolver.SourceInputSnapshotDiagnostics firstDiagnostics =
                resolver.LastSourceInputSnapshotDiagnostics!;
            string prioritiesPath = Path.Combine(root, "data", "priorities.xml");
            File.WriteAllText(
                prioritiesPath,
                File.ReadAllText(prioritiesPath).Replace(
                    "<attributes>24</attributes>",
                    "<attributes>23</attributes>",
                    StringComparison.Ordinal));

            Assert.IsTrue(firstContext.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority frozen));
            Assert.IsFalse(frozen.IsAuthoritative);
            CollectionAssert.Contains(
                frozen.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
            Assert.AreEqual(
                beforeDrift.EffectivePrioritiesInputsDigest,
                frozen.EffectivePrioritiesInputsDigest);
            Assert.AreEqual(
                firstDiagnostics.PhysicalReadCount,
                resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
            CollectionAssert.Contains(
                resolver.LastSourceInputSnapshotDiagnostics!.DriftedPaths.ToList(),
                prioritiesPath);
            Assert.IsTrue(
                resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadsByPath.Values
                    .All(count => count == 1));

            ICharacterSourceDataContext secondContext = resolver.TryCreateContext(CharacterXml())!;
            Assert.IsTrue(secondContext.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority afterDrift));
            Assert.AreNotEqual(beforeDrift.AuthorityDigest, afterDrift.AuthorityDigest);
            Assert.AreNotEqual(
                beforeDrift.EffectivePrioritiesInputsDigest,
                afterDrift.EffectivePrioritiesInputsDigest);
            Assert.IsTrue(
                resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadsByPath.Values
                    .All(count => count == 1));
            Assert.IsTrue(
                resolver.LastSourceInputSnapshotDiagnostics!.PhysicalXmlParsesByPath.Values
                    .All(count => count == 1));
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Creation_source_context_rejects_same_length_bytes_with_restored_write_time()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            string prioritiesPath = Path.Combine(root, "data", "priorities.xml");
            var overlays = new FileSystemContentOverlayCatalogService(root, root, null);
            var resolver = new FileSystemCharacterSourceDataResolver(overlays);
            ICharacterSourceDataContext context = resolver.TryCreateContext(CharacterXml())!;

            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority initial));
            Assert.IsTrue(initial.IsAuthoritative, string.Join(",", initial.Blockers));
            int readsBeforeDrift = resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount;
            DateTime capturedWriteTime = File.GetLastWriteTimeUtc(prioritiesPath);
            string original = File.ReadAllText(prioritiesPath);
            string tampered = original.Replace(
                "<attributes>24</attributes>",
                "<attributes>23</attributes>",
                StringComparison.Ordinal);
            Assert.AreEqual(original.Length, tampered.Length);
            File.WriteAllText(prioritiesPath, tampered);
            File.SetLastWriteTimeUtc(prioritiesPath, capturedWriteTime);

            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority drifted));

            Assert.IsFalse(drifted.IsAuthoritative);
            CollectionAssert.Contains(
                drifted.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
            Assert.AreEqual(
                readsBeforeDrift,
                resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
            CollectionAssert.Contains(
                resolver.LastSourceInputSnapshotDiagnostics!.DriftedPaths.ToList(),
                prioritiesPath);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Creation_source_context_fallback_rehash_rejects_restored_metadata_bytes()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            string prioritiesPath = Path.Combine(root, "data", "priorities.xml");
            var overlays = new FileSystemContentOverlayCatalogService(root, root, null);
            var resolver = new FileSystemCharacterSourceDataResolver(
                overlays,
                afterSourceBytesRead: null,
                useStrongChangeIdentity: false);
            ICharacterSourceDataContext context = resolver.TryCreateContext(CharacterXml())!;

            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority initial));
            Assert.IsTrue(initial.IsAuthoritative, string.Join(",", initial.Blockers));
            int captureReads = resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount;
            int validationReads = resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount;
            DateTime capturedWriteTime = File.GetLastWriteTimeUtc(prioritiesPath);
            string original = File.ReadAllText(prioritiesPath);
            File.WriteAllText(
                prioritiesPath,
                original.Replace(
                    "<attributes>24</attributes>",
                    "<attributes>23</attributes>",
                    StringComparison.Ordinal));
            File.SetLastWriteTimeUtc(prioritiesPath, capturedWriteTime);

            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority drifted));

            Assert.IsFalse(drifted.IsAuthoritative);
            CollectionAssert.Contains(
                drifted.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
            Assert.AreEqual(
                captureReads,
                resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount);
            Assert.IsTrue(
                resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount > validationReads);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.ValidationBytesRead > 0L);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    [DataRow(65535)]
    [DataRow(65536)]
    [DataRow(65537)]
    [DataRow(131071)]
    [DataRow(131072)]
    public void Creation_source_context_validates_bytes_across_stream_buffer_boundaries(int changedOffset)
    {
        string root = CreateOperationSourceFixture();
        try
        {
            string path = Path.Combine(root, "data", "priorities.xml");
            File.AppendAllText(path, "<!--" + new string('x', 192 * 1024) + "-->");
            byte[] original = File.ReadAllBytes(path);
            Assert.AreEqual((byte)'x', original[changedOffset]);
            DateTime originalTime = File.GetLastWriteTimeUtc(path);
            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(root, root, null), null,
                useStrongChangeIdentity: false);
            using var scope = resolver.CreateOperationScope();
            var context = scope.TryCreateContext(CharacterXml());
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var before));
            Assert.IsTrue(before.IsAuthoritative, string.Join(",", before.Blockers));
            Assert.AreSame(context, scope.TryCreateContext(CharacterXml()),
                "An unchanged multi-buffer source must remain usable.");
            int reads = resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount;

            byte[] changed = (byte[])original.Clone();
            changed[changedOffset] = (byte)'y';
            File.WriteAllBytes(path, changed);
            File.SetLastWriteTimeUtc(path, originalTime);
            Assert.IsNull(scope.TryCreateContext(CharacterXml()),
                "Equal size and restored timestamp cannot hide byte drift at a buffer boundary.");
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
            Assert.AreEqual(reads, resolver.LastSourceInputSnapshotDiagnostics.PhysicalReadCount);

            File.WriteAllBytes(path, original);
            File.SetLastWriteTimeUtc(path, originalTime);
            Assert.IsNull(scope.TryCreateContext(CharacterXml()), "Observed drift remains poisoned on ABA.");
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Creation_source_context_rejects_atomic_same_metadata_replacement()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            string prioritiesPath = Path.Combine(root, "data", "priorities.xml");
            var overlays = new FileSystemContentOverlayCatalogService(root, root, null);
            var resolver = new FileSystemCharacterSourceDataResolver(overlays);
            ICharacterSourceDataContext context = resolver.TryCreateContext(CharacterXml())!;

            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority initial));
            Assert.IsTrue(initial.IsAuthoritative, string.Join(",", initial.Blockers));
            int readsBeforeDrift = resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount;
            DateTime capturedWriteTime = File.GetLastWriteTimeUtc(prioritiesPath);
            FileAttributes capturedAttributes = File.GetAttributes(prioritiesPath);
            string original = File.ReadAllText(prioritiesPath);
            string replacementPath = Path.Combine(root, "priorities-replacement.xml");
            File.WriteAllText(
                replacementPath,
                original.Replace(
                    "<attributes>24</attributes>",
                    "<attributes>23</attributes>",
                    StringComparison.Ordinal));
            File.SetLastWriteTimeUtc(replacementPath, capturedWriteTime);
            File.SetAttributes(replacementPath, capturedAttributes);
            File.Move(replacementPath, prioritiesPath, overwrite: true);

            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority drifted));

            Assert.IsFalse(drifted.IsAuthoritative);
            CollectionAssert.Contains(
                drifted.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
            Assert.AreEqual(
                readsBeforeDrift,
                resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
            CollectionAssert.Contains(
                resolver.LastSourceInputSnapshotDiagnostics!.DriftedPaths.ToList(),
                prioritiesPath);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Creation_source_context_rejects_new_overlay_fragment_without_reading_it()
    {
        string root = CreateTempDirectory();
        string amendsRoot = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            WriteOverlay(amendsRoot, "authorized-pack", priority: 10, deviceRating: 4);
            var overlays = new FileSystemContentOverlayCatalogService(root, root, amendsRoot);
            var resolver = new FileSystemCharacterSourceDataResolver(overlays);
            ICharacterSourceDataContext context = resolver.TryCreateContext(CharacterXml())!;

            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority initial));
            Assert.IsTrue(initial.IsAuthoritative, string.Join(",", initial.Blockers));
            int readsBeforeDrift = resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount;
            string fragmentPath = Path.Combine(
                amendsRoot,
                "authorized-pack",
                "data",
                "priorities.fragment.xml");
            File.WriteAllText(fragmentPath, "<chummer><priorities /></chummer>");

            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority drifted));

            Assert.IsFalse(drifted.IsAuthoritative);
            CollectionAssert.Contains(
                drifted.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
            Assert.AreEqual(
                readsBeforeDrift,
                resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.DirectoryValidationCount > 0);
            Assert.IsFalse(
                resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadsByPath.ContainsKey(fragmentPath));
        }
        finally
        {
            DeleteTempDirectory(amendsRoot);
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Creation_source_context_rejects_new_custom_amendment_without_reading_it()
    {
        string root = CreateTempDirectory();
        try
        {
            const string customSetting =
                "<customdatadirectoryname><directoryname>Authorized Custom</directoryname>"
                + "<order>0</order><enabled>True</enabled></customdatadirectoryname>";
            WriteBaseContent(
                root,
                customSetting,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            string customRoot = Path.Combine(root, "customdata", "Authorized Custom");
            Directory.CreateDirectory(customRoot);
            var overlays = new FileSystemContentOverlayCatalogService(root, root, null);
            var resolver = new FileSystemCharacterSourceDataResolver(overlays);
            ICharacterSourceDataContext context = resolver.TryCreateContext(
                CharacterXml(
                    "<customdatadirectorynames><directoryname>Authorized Custom</directoryname>"
                    + "</customdatadirectorynames>"))!;

            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority initial));
            Assert.IsTrue(initial.IsAuthoritative, string.Join(",", initial.Blockers));
            int readsBeforeDrift = resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount;
            string amendmentPath = Path.Combine(customRoot, "amend_priorities.xml");
            File.WriteAllText(
                amendmentPath,
                "<chummer><priortysumtotenvalues><A>5</A></priortysumtotenvalues></chummer>");

            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority drifted));

            Assert.IsFalse(drifted.IsAuthoritative);
            CollectionAssert.Contains(
                drifted.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
            Assert.AreEqual(
                readsBeforeDrift,
                resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.DirectoryValidationCount > 0);
            Assert.IsFalse(
                resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadsByPath.ContainsKey(amendmentPath));
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Creation_source_context_fails_closed_on_mid_capture_same_metadata_mutation()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            bool mutated = false;
            var overlays = new FileSystemContentOverlayCatalogService(root, root, null);
            var resolver = new FileSystemCharacterSourceDataResolver(
                overlays,
                path =>
                {
                    if (mutated
                        || !string.Equals(
                            Path.GetFileName(path),
                            "priorities.xml",
                            StringComparison.Ordinal))
                    {
                        return;
                    }

                    mutated = true;
                    DateTime capturedWriteTime = File.GetLastWriteTimeUtc(path);
                    string original = File.ReadAllText(path);
                    string tampered = original.Replace(
                        "<attributes>24</attributes>",
                        "<attributes>23</attributes>",
                        StringComparison.Ordinal);
                    Assert.AreEqual(original.Length, tampered.Length);
                    File.WriteAllText(path, tampered);
                    File.SetLastWriteTimeUtc(path, capturedWriteTime);
                });

            ICharacterSourceDataContext? context = resolver.TryCreateContext(CharacterXml());

            Assert.IsTrue(mutated);
            if (context is not null)
            {
                bool resolved = context.TryResolveCreationPrerequisiteAuthority(
                    out CharacterCreationPrerequisiteAuthority authority);
                Assert.IsTrue(!resolved || !authority.IsAuthoritative);
            }
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Creation_source_context_preserves_byte_bound_quality_digest_but_rejects_unrelated_source_drift()
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(
                root,
                "settings.xml",
                "priorities.xml",
                "metatypes.xml",
                "skills.xml",
                "qualities.xml");
            string prioritiesPath = Path.Combine(root, "data", "priorities.xml");
            var overlays = new FileSystemContentOverlayCatalogService(root, root, null);
            var resolver = new FileSystemCharacterSourceDataResolver(overlays);
            ICharacterSourceDataContext context = resolver.TryCreateContext(CharacterXml())!;

            Assert.IsTrue(context.TryResolveCreationQualitiesAuthority(
                out CharacterCreationQualitiesAuthority initial));
            Assert.IsTrue(initial.IsAuthoritative, string.Join(",", initial.Blockers));
            DateTime capturedWriteTime = File.GetLastWriteTimeUtc(prioritiesPath);
            string original = File.ReadAllText(prioritiesPath);
            string tampered = original.Replace(
                "<attributes>24</attributes>",
                "<attributes>23</attributes>",
                StringComparison.Ordinal);
            Assert.AreEqual(original.Length, tampered.Length);
            Assert.AreNotEqual(original, tampered);
            File.WriteAllText(prioritiesPath, tampered);
            File.SetLastWriteTimeUtc(prioritiesPath, capturedWriteTime);

            Assert.IsTrue(context.TryResolveCreationQualitiesAuthority(
                out CharacterCreationQualitiesAuthority drifted));

            Assert.IsFalse(drifted.IsAuthoritative);
            CollectionAssert.Contains(
                drifted.Blockers.ToList(),
                CharacterCreationQualitiesBlockers.AuthorityUnavailable);
            Assert.AreEqual(initial.SourceDigest, drifted.SourceDigest);
            Assert.IsTrue(CharacterCreationQualitiesRules.DigestsEqual(
                drifted.SourceDigest,
                initial.SourceDigest));

            var freshResolver = new FileSystemCharacterSourceDataResolver(overlays);
            ICharacterSourceDataContext freshContext = freshResolver.TryCreateContext(CharacterXml())!;
            Assert.IsTrue(freshContext.TryResolveCreationQualitiesAuthority(
                out CharacterCreationQualitiesAuthority fresh));
            Assert.IsTrue(fresh.IsAuthoritative, string.Join(",", fresh.Blockers));
            Assert.AreEqual(fresh.SourceDigest, drifted.SourceDigest);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Creation_source_context_rejects_skill_source_drift_for_creation_and_direct_skill_lookups()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            WriteSkillsAuthorityFixture(root);
            string skillsPath = Path.Combine(root, "data", "skills.xml");
            var overlays = new FileSystemContentOverlayCatalogService(root, root, null);
            var resolver = new FileSystemCharacterSourceDataResolver(overlays);
            ICharacterSourceDataContext context = resolver.TryCreateContext(CharacterXml())!;

            Assert.IsTrue(context.TryResolveCreationSkillsAuthority(
                out CharacterCreationSkillsAuthority initial));
            Assert.IsTrue(initial.IsAuthoritative, string.Join(",", initial.Blockers));
            Assert.IsTrue(context.TryResolveActiveSkillSource(
                "30000000-0000-0000-0000-000000000001",
                out _));
            int captureReads = resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount;
            int captureParses = resolver.LastSourceInputSnapshotDiagnostics.PhysicalXmlParseCount;
            int validationReads = resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount;
            Assert.IsTrue(context.TryResolveCreationSkillsAuthority(out var unchanged));
            Assert.IsTrue(unchanged.IsAuthoritative, string.Join(",", unchanged.Blockers));
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.ValidationReadCount > validationReads,
                "Even unchanged native metadata needs byte validation; coarse ctime can repeat between writes.");
            DateTime capturedWriteTime = File.GetLastWriteTimeUtc(skillsPath);
            string original = File.ReadAllText(skillsPath);
            string tampered = original.Replace("<name>Running</name>", "<name>Runnong</name>", StringComparison.Ordinal);
            Assert.AreEqual(original.Length, tampered.Length);
            Assert.AreNotEqual(original, tampered);
            File.WriteAllText(skillsPath, tampered);
            File.SetLastWriteTimeUtc(skillsPath, capturedWriteTime);

            Assert.IsTrue(context.TryResolveCreationSkillsAuthority(
                out CharacterCreationSkillsAuthority drifted));
            Assert.IsFalse(drifted.IsAuthoritative);
            CollectionAssert.Contains(
                drifted.Blockers.ToList(),
                CharacterCreationSkillsBlockers.SkillsSourceDrift);
            Assert.IsFalse(context.TryResolveActiveSkillSource(
                "30000000-0000-0000-0000-000000000001",
                out _));
            Assert.AreEqual(
                captureReads,
                resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount);
            Assert.AreEqual(
                captureParses,
                resolver.LastSourceInputSnapshotDiagnostics.PhysicalXmlParseCount);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Creation_source_context_rejects_gear_source_drift_without_reopening_or_reparsing()
    {
        string root = CreateTempDirectory();
        try
        {
            CopyCanonicalDataFiles(
                root,
                "settings.xml",
                "priorities.xml",
                "metatypes.xml",
                "skills.xml",
                "gear.xml");
            string gearPath = Path.Combine(root, "data", "gear.xml");
            var overlays = new FileSystemContentOverlayCatalogService(root, root, null);
            var resolver = new FileSystemCharacterSourceDataResolver(overlays);
            ICharacterSourceDataContext context = resolver.TryCreateContext(CharacterXml())!;

            Assert.IsTrue(context.TryResolveCreationGearAuthority(
                out CharacterCreationGearAuthority initial));
            Assert.IsTrue(initial.IsAuthoritative, string.Join(",", initial.Blockers));
            int captureReads = resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount;
            int captureParses = resolver.LastSourceInputSnapshotDiagnostics.PhysicalXmlParseCount;
            RewriteFirstElementValueSameLength(gearPath, "name");

            Assert.IsTrue(context.TryResolveCreationGearAuthority(
                out CharacterCreationGearAuthority drifted));
            Assert.IsFalse(drifted.IsAuthoritative);
            CollectionAssert.Contains(
                drifted.Blockers.ToList(),
                CharacterCreationGearBlockers.AuthorityUnavailable);
            Assert.AreEqual(initial.SourceDigest, drifted.SourceDigest);
            Assert.AreEqual(
                captureReads,
                resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount);
            Assert.AreEqual(
                captureParses,
                resolver.LastSourceInputSnapshotDiagnostics.PhysicalXmlParseCount);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Creation_source_context_freezes_mutable_overlay_catalog_and_new_context_uses_replacement_graph()
    {
        string root = CreateTempDirectory();
        string overlayRoot = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            string overlayData = Path.Combine(overlayRoot, "data");
            Directory.CreateDirectory(overlayData);
            string basePriorities = File.ReadAllText(Path.Combine(root, "data", "priorities.xml"));
            string replacementPriorities = basePriorities.Replace(
                "<attributes>24</attributes>",
                "<attributes>23</attributes>",
                StringComparison.Ordinal);
            Assert.AreNotEqual(basePriorities, replacementPriorities);
            File.WriteAllText(Path.Combine(overlayData, "priorities.xml"), replacementPriorities);
            var mutablePacks = new List<ContentOverlayPack>
            {
                new(
                    "replace-priorities",
                    "Replace priorities",
                    overlayRoot,
                    overlayData,
                    Path.Combine(overlayRoot, "lang"),
                    100,
                    true,
                    ContentOverlayModes.ReplaceFile,
                    string.Empty)
            };
            var overlays = new MutableContentOverlayCatalogService(
                Path.Combine(root, "data"),
                Path.Combine(root, "lang"),
                mutablePacks);
            var resolver = new FileSystemCharacterSourceDataResolver(overlays);
            ICharacterSourceDataContext frozenContext = resolver.TryCreateContext(CharacterXml())!;

            Assert.IsTrue(frozenContext.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority replacement));
            Assert.IsTrue(replacement.IsAuthoritative, string.Join(",", replacement.Blockers));
            mutablePacks.Clear();
            Assert.IsTrue(frozenContext.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority stillReplacement));
            Assert.IsTrue(stillReplacement.IsAuthoritative, string.Join(",", stillReplacement.Blockers));
            Assert.AreEqual(replacement.AuthorityDigest, stillReplacement.AuthorityDigest);
            Assert.AreEqual(
                replacement.EffectivePrioritiesInputsDigest,
                stillReplacement.EffectivePrioritiesInputsDigest);

            ICharacterSourceDataContext baseContext = resolver.TryCreateContext(CharacterXml())!;
            Assert.IsTrue(baseContext.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority baseAuthority));
            Assert.IsTrue(baseAuthority.IsAuthoritative, string.Join(",", baseAuthority.Blockers));
            Assert.AreNotEqual(
                replacement.EffectivePrioritiesInputsDigest,
                baseAuthority.EffectivePrioritiesInputsDigest);
            Assert.AreNotEqual(replacement.AuthorityDigest, baseAuthority.AuthorityDigest);
        }
        finally
        {
            DeleteTempDirectory(overlayRoot);
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Creation_source_context_rejects_new_higher_version_custom_directory_membership()
    {
        string root = CreateTempDirectory();
        try
        {
            const string customId = "4b3a4c48-d2af-4e46-9d27-9f06eab83c0c";
            WriteBaseContent(
                root,
                $"<customdatadirectoryname><directoryname>{customId}&gt;1.0</directoryname>"
                + "<order>0</order><enabled>True</enabled></customdatadirectoryname>",
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            string customDataRoot = Path.Combine(root, "customdata");
            string versionTwoRoot = Path.Combine(customDataRoot, "Rules v2");
            Directory.CreateDirectory(versionTwoRoot);
            File.WriteAllText(
                Path.Combine(versionTwoRoot, "manifest.xml"),
                $"<manifest><guid>{customId}</guid><version>2.0.0</version></manifest>");
            var overlays = new FileSystemContentOverlayCatalogService(root, root, null);
            var resolver = new FileSystemCharacterSourceDataResolver(overlays);
            ICharacterSourceDataContext context = resolver.TryCreateContext(
                CharacterXml(
                    "<customdatadirectorynames><directoryname>Rules v2</directoryname>"
                    + "</customdatadirectorynames>"))!;

            Assert.IsTrue(context.TryResolveCreationSourceProfile(out _));
            int readsBeforeDrift = resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount;
            string versionThreeRoot = Path.Combine(customDataRoot, "Rules v3");
            Directory.CreateDirectory(versionThreeRoot);
            string manifestPath = Path.Combine(versionThreeRoot, "manifest.xml");
            File.WriteAllText(
                manifestPath,
                $"<manifest><guid>{customId}</guid><version>3.0.0</version></manifest>");

            Assert.IsFalse(context.TryResolveCreationSourceProfile(out _));
            Assert.AreEqual(
                readsBeforeDrift,
                resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.SourceDriftDetected);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics.DirectoryValidationCount > 0);
            Assert.IsFalse(
                resolver.LastSourceInputSnapshotDiagnostics.PhysicalReadsByPath.ContainsKey(manifestPath));
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Creation_source_context_rejects_symlink_target_drift_without_reopening_cached_bytes()
    {
        if (OperatingSystem.IsWindows())
            return;

        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            string prioritiesPath = Path.Combine(root, "data", "priorities.xml");
            string firstTarget = Path.Combine(root, "data", "priorities-a.xml");
            string secondTarget = Path.Combine(root, "data", "priorities-b.xml");
            File.Move(prioritiesPath, firstTarget);
            File.WriteAllText(
                secondTarget,
                File.ReadAllText(firstTarget).Replace(
                    "<attributes>24</attributes>",
                    "<attributes>23</attributes>",
                    StringComparison.Ordinal));
            File.CreateSymbolicLink(prioritiesPath, Path.GetFileName(firstTarget));
            var overlays = new FileSystemContentOverlayCatalogService(root, root, null);
            var resolver = new FileSystemCharacterSourceDataResolver(overlays);
            ICharacterSourceDataContext context = resolver.TryCreateContext(CharacterXml())!;

            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority initial));
            Assert.IsTrue(initial.IsAuthoritative, string.Join(",", initial.Blockers));
            int readsBeforeDrift = resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount;

            File.Delete(prioritiesPath);
            File.CreateSymbolicLink(prioritiesPath, Path.GetFileName(secondTarget));
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority drifted));

            Assert.IsFalse(drifted.IsAuthoritative);
            CollectionAssert.Contains(
                drifted.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
            Assert.AreEqual(
                readsBeforeDrift,
                resolver.LastSourceInputSnapshotDiagnostics!.PhysicalReadCount);
            Assert.IsTrue(resolver.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
            CollectionAssert.Contains(
                resolver.LastSourceInputSnapshotDiagnostics!.DriftedPaths.ToList(),
                prioritiesPath);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Standard_priority_skills_matrix_tampering_is_not_authoritative()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            string path = Path.Combine(root, "data", "priorities.xml");
            string original = File.ReadAllText(path);
            string tampered = original.Replace(
                "<skills>46</skills>",
                "<skills>45</skills>",
                StringComparison.Ordinal);
            Assert.AreNotEqual(original, tampered);
            File.WriteAllText(path, tampered);

            ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority authority));
            Assert.IsFalse(authority.IsAuthoritative);
            Assert.IsTrue(
                authority.Blockers.Contains(
                    CharacterCreationPrerequisiteBlockers.PriorityRowsInvalid,
                    StringComparer.Ordinal),
                string.Join(",", authority.Blockers));
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Priority_authority_projects_special_movement_without_invalidating_heritage()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            string metatypesPath = Path.Combine(root, "data", "metatypes.xml");
            string original = File.ReadAllText(metatypesPath);
            string special = original.Replace(
                "<bonus/><source>SR5</source>",
                "<movement>Special</movement><bonus/><source>SR5</source>",
                StringComparison.Ordinal);
            Assert.AreNotEqual(original, special);
            File.WriteAllText(metatypesPath, special);

            ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority authority));
            Assert.IsTrue(authority.IsAuthoritative, string.Join(",", authority.Blockers));
            CharacterCreationPriorityHeritageOptionProjection[] humans = authority.Options
                .Where(option => option.CategoryId == CharacterCreationPriorityCategoryIds.Heritage)
                .SelectMany(option => option.HeritageOptions)
                .Where(heritage => heritage.MetatypeName == "Human")
                .ToArray();
            Assert.IsGreaterThan(0, humans.Length);
            Assert.IsTrue(humans.All(heritage => heritage.IsEnabled));
            Assert.IsTrue(humans.All(heritage => heritage.Movement.IsSpecial));
            Assert.IsTrue(humans.All(heritage => heritage.Movement ==
                CharacterCreationMetatypeMovementProjection.Special));
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Creation_skills_projects_enabled_free_knowledge_points_bound_to_exact_character_xml()
    {
        string characterXml = CharacterXml(
            "<improvements>"
            + "<improvement><val>3</val><condition/><improvementttype>FreeKnowledgeSkills</improvementttype>"
            + "<custom>False</custom><addtorating>False</addtorating><enabled>True</enabled></improvement>"
            + "<improvement><val>99</val><condition/><improvementttype>FreeKnowledgeSkills</improvementttype>"
            + "<custom>False</custom><addtorating>False</addtorating><enabled>False</enabled></improvement>"
            + "</improvements>");
        ICharacterSourceDataContext context = CreateContext(FindCoreRoot(), characterXml)!;

        Assert.IsTrue(context.TryResolveCreationSkillsAuthority(
            out CharacterCreationSkillsAuthority authority));
        Assert.IsTrue(
            authority.IsAuthoritative,
            $"{string.Join(",", authority.Blockers)}; active={authority.ActiveSkills.Count}; "
            + $"knowledge={authority.KnowledgeSkills.Count}; groups={authority.SkillGroups.Count}; "
            + $"contributions={authority.KnowledgePointContributions.Count}");
        Assert.IsTrue(CharacterCreationSkillsDraftIntegrity.IsValidAuthority(authority));
        CharacterCreationKnowledgePointContribution contribution =
            authority.KnowledgePointContributions.Single();
        Assert.AreEqual(3, contribution.Points);
        Assert.AreEqual(
            CharacterCreationFoundationDraftLedgerIntegrity.ComputeRawCharacterXmlDigest(characterXml),
            contribution.SourceCharacterXmlDigest);
        Assert.IsTrue(CharacterCreationSkillsDigest.IsCanonical(contribution.SourceDigest));
        CollectionAssert.Contains(authority.SourceAnchorIds.ToList(), "character.xml#improvements");
    }

    [TestMethod]
    [DataRow("", "", 1, false, false)]
    [DataRow("<karmaquality>2</karmaquality>", "<exceedpositivequalitiescostdoubled>True</exceedpositivequalitiescostdoubled><exceednegativequalitiesnobonus>True</exceednegativequalitiesnobonus>", 2, true, true)]
    [DataRow("<karmaquality>0</karmaquality>", "<exceednegativequalitieslimit>True</exceednegativequalitieslimit>", 0, false, true)]
    [DataRow("<karmaquality>3</karmaquality>", "<exceednegativequalitieslimit>True</exceednegativequalitieslimit><exceednegativequalitiesnobonus>False</exceednegativequalitiesnobonus>", 3, false, false)]
    public void Creation_qualities_projects_exact_cost_policy_without_scaling_source_instances(
        string karmaXml, string rulesXml, int multiplier, bool doublePositive, bool capNegative)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteQualityCostPolicyFixture(root, karmaXml, rulesXml);
            var context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationQualitiesAuthority(out var authority));
            Assert.IsTrue(authority.IsAuthoritative, string.Join(",", authority.Blockers));
            Assert.AreEqual(new CharacterCreationQualityCostPolicy(multiplier, doublePositive, capNegative),
                authority.CostPolicy ?? CharacterCreationQualityCostPolicy.Default);
            var option = authority.Options.Single();
            Assert.IsTrue(option.IsSelectable, option.DisableReasonKey);
            Assert.AreEqual(15, option.KarmaCost);
            Assert.AreEqual("15", XElement.Parse(option.SourceNodeXml).Element("karma")!.Value);
            Assert.AreEqual(authority.AuthorityDigest, CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority));

            string path = Path.Combine(root, "data", "settings.xml");
            var settings = XDocument.Load(path);
            settings.Root!.Element("settings")!.Element("setting")!.Element("karmacost")!
                .SetElementValue("karmaquality", multiplier + 1);
            settings.Save(path);
            Assert.IsTrue(CreateContext(root, CharacterXml())!.TryResolveCreationQualitiesAuthority(out var changed));
            Assert.IsTrue(changed.IsAuthoritative, string.Join(",", changed.Blockers));
            Assert.AreNotEqual(authority.AuthorityDigest, changed.AuthorityDigest);
            Assert.AreNotEqual(authority.ProfileDigest, changed.ProfileDigest);
            Assert.AreNotEqual(authority.GmPolicyDigest, changed.GmPolicyDigest);
            Assert.IsFalse(context.TryResolveCreationQualitiesAuthority(out var stale) && stale.IsAuthoritative,
                "An already captured profile must not silently adopt new quality arithmetic.");
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("<karmaquality>-1</karmaquality>", "")]
    [DataRow("<karmaquality>1.5</karmaquality>", "")]
    [DataRow("<karmaquality>2147483648</karmaquality>", "")]
    [DataRow("<karmaquality>2</karmaquality><karmaquality>2</karmaquality>", "")]
    [DataRow("<karmaquality arbitrary='true'>2</karmaquality>", "")]
    [DataRow("<karmaquality><value>2</value></karmaquality>", "")]
    [DataRow("<karmaquality> 2</karmaquality>", "")]
    [DataRow("", "<exceedpositivequalitiescostdoubled>yes</exceedpositivequalitiescostdoubled>")]
    [DataRow("", "<exceednegativequalitiesnobonus/>")]
    [DataRow("", "<exceednegativequalitieslimit>True</exceednegativequalitieslimit><exceednegativequalitieslimit>True</exceednegativequalitieslimit>")]
    [DataRow("", "<karmacost><karmaquality>1</karmaquality></karmacost>")]
    public void Creation_qualities_rejects_malformed_or_ambiguous_cost_policy(string karmaXml, string rulesXml)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteQualityCostPolicyFixture(root, karmaXml, rulesXml);
            var context = CreateContext(root, CharacterXml());
            Assert.IsNotNull(context);
            Assert.IsFalse(context.TryResolveCreationQualitiesAuthority(out var authority) && authority.IsAuthoritative);
        }
        finally { DeleteTempDirectory(root); }
    }

    private static void WriteQualityCostPolicyFixture(string root, string karmaXml, string rulesXml)
    {
        WriteBaseContent(root, string.Empty,
            "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
            + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable><sumtoten>10</sumtoten>"
            + "<qualitykarmalimit>25</qualitykarmalimit><exceedpositivequalities>True</exceedpositivequalities>"
            + "<exceednegativequalities>True</exceednegativequalities>" + rulesXml);
        string path = Path.Combine(root, "data", "settings.xml");
        File.WriteAllText(path, File.ReadAllText(path).Replace("<karmaattribute>5</karmaattribute>",
            "<karmaattribute>5</karmaattribute>" + karmaXml, StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(root, "data", "qualities.xml"),
            "<chummer><qualities><quality><id>50000000-0000-0000-0000-000000000001</id>"
            + "<name>Bound positive quality</name><category>Positive</category><karma>15</karma><nolevels/>"
            + "<source>SR5</source><page>1</page><bonus/></quality></qualities></chummer>");
    }

    [TestMethod]
    public void Creation_qualities_projects_profile_caps_stable_options_and_fail_closed_rows()
    {
        ICharacterSourceDataContext context = CreateContext(FindCoreRoot(), CharacterXml())!;

        Assert.IsTrue(context.TryResolveCreationQualitiesAuthority(
            out CharacterCreationQualitiesAuthority authority));
        Assert.IsTrue(authority.IsAuthoritative, string.Join(",", authority.Blockers));
        Assert.IsGreaterThan(0, authority.QualityKarmaLimit);
        Assert.IsNull(authority.CostPolicy, "The canonical default retains its pre-policy authority bytes.");
        Assert.AreEqual(CharacterCreationSkillsDigest.Compute(new
        {
            Schema = "chummer.sr5.priority-creation-qualities-gm-policy.v1",
            QualityKarmaLimit = authority.QualityKarmaLimit,
            MayExceedPositive = authority.MayExceedPositiveQualityLimit,
            MayExceedNegative = authority.MayExceedNegativeQualityLimit,
            MetagenicLimit = authority.MetagenicLimit
        }), authority.GmPolicyDigest);
        Assert.AreEqual(CharacterCreationSkillsDigest.Compute(new
        {
            Schema = "chummer.sr5.priority-creation-qualities-runtime.v1",
            SourceSelectionByStableOptionId = true,
            RequirementAndFollowUpChoicesFailClosed = true,
            NoCharacterWriteBeforeFinalization = true,
            FullLegacySourceNodeCaptured = true,
            SourceNodeDigestBoundToSelection = true,
            SupportedLegacyEffects = new[] { "ambidextrous:v1", "friendsinhighplaces:v1", "erased:v1", "overclocker:v1" }
        }), authority.RuntimeDigest);
        Assert.IsGreaterThan(0, authority.Options.Count);
        Assert.IsTrue(authority.Options.Any(static option => option.IsSelectable));
        Assert.IsTrue(authority.Options.Any(static option => !option.IsSelectable));
        Assert.AreEqual(
            authority.Options.Count,
            authority.Options.Select(static option => option.OptionId)
                .Distinct(StringComparer.Ordinal).Count());
        Assert.IsTrue(authority.Options.All(option =>
            CharacterCreationQualitiesRules.DigestsEqual(
                option.OptionDigest,
                CharacterCreationQualitiesRules.ComputeOptionDigest(option))));
        Assert.IsTrue(authority.Options.All(option =>
            CharacterCreationQualitiesRules.DigestsEqual(
                option.SourceNodeDigest,
                CharacterCreationQualitiesRules.ComputeSourceNodeDigest(
                    option.SourceNodeXml))));
        Assert.IsTrue(CharacterCreationQualitiesRules.DigestsEqual(
            authority.AuthorityDigest,
            CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority)));
    }

    [TestMethod]
    public void Creation_skills_rejects_free_knowledge_points_with_unproven_scope_fields()
    {
        string characterXml = CharacterXml(
            "<improvements><improvement><val>3</val><target>forged-scope</target>"
            + "<condition/><improvementttype>FreeKnowledgeSkills</improvementttype>"
            + "<custom>False</custom><addtorating>False</addtorating><enabled>True</enabled>"
            + "</improvement></improvements>");
        ICharacterSourceDataContext context = CreateContext(FindCoreRoot(), characterXml)!;

        Assert.IsTrue(context.TryResolveCreationSkillsAuthority(
            out CharacterCreationSkillsAuthority authority));
        Assert.IsFalse(authority.IsAuthoritative);
        CollectionAssert.Contains(
            authority.Blockers.ToList(),
            CharacterCreationSkillsBlockers.KnowledgeContributionAuthorityUnsupported);
    }

    [TestMethod]
    public void Creation_skills_rejects_malformed_or_ambiguous_projected_scalars()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            string[] malformedActiveRows =
            [
                "<id>30000000-0000-0000-0000-000000000001</id>"
                + "<name>Running</name><name>Forged Running</name><attribute>AGI</attribute>"
                + "<category>Physical Active</category><default>True</default>"
                + "<skillgroup>Athletics</skillgroup><exotic>False</exotic><specs/>"
                + "<source>SR5</source>",
                "<id>30000000-0000-0000-0000-000000000001</id>"
                + "<name>Running</name><attribute>AGI</attribute><category>Physical Active</category>"
                + "<default>True</default><skillgroup>Athletics</skillgroup>"
                + "<exotic>not-a-boolean</exotic><specs/><source>SR5</source>",
                "<id>30000000-0000-0000-0000-000000000001</id>"
                + "<name>Running</name><attribute>AGI</attribute><category>Physical Active</category>"
                + "<default>True</default><skillgroup> </skillgroup><exotic>False</exotic>"
                + "<specs/><source>SR5</source>",
                "<id>30000000-0000-0000-0000-000000000001</id>"
                + "<name>Running</name><attribute code=\"forged\">AGI</attribute>"
                + "<category>Physical Active</category><default>True</default>"
                + "<skillgroup>Athletics</skillgroup><exotic>False</exotic><specs/>"
                + "<source>SR5</source>"
            ];
            foreach (string malformed in malformedActiveRows)
            {
                WriteSkillsAuthorityFixture(root, malformed);
                ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;
                Assert.IsNotNull(context);
                Assert.IsTrue(context.TryResolveCreationSkillsAuthority(
                    out CharacterCreationSkillsAuthority authority));
                Assert.IsFalse(authority.IsAuthoritative);
                CollectionAssert.Contains(
                    authority.Blockers.ToList(),
                    CharacterCreationSkillsBlockers.AuthorityUnavailable);
            }
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Creation_skills_rejects_selected_custom_skills_overlay()
    {
        string root = CreateTempDirectory();
        try
        {
            const string directoryName = "Skill Rules";
            WriteBaseContent(
                root,
                $"<customdatadirectoryname><directoryname>{directoryName}</directoryname>"
                + "<order>0</order><enabled>True</enabled></customdatadirectoryname>",
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            WriteSkillsAuthorityFixture(root);
            string customRoot = Path.Combine(root, "customdata", directoryName);
            Directory.CreateDirectory(customRoot);
            File.WriteAllText(
                Path.Combine(customRoot, "custom_skills.xml"),
                "<chummer><skills><skill><id>30000000-0000-0000-0000-000000000099</id>"
                + "<name>Forged Skill</name><attribute>AGI</attribute><category>Physical Active</category>"
                + "<source>SR5</source></skill></skills></chummer>");

            ICharacterSourceDataContext context = CreateContext(
                root,
                CharacterXml($"<customdatadirectorynames><directoryname>{directoryName}</directoryname>"
                             + "</customdatadirectorynames>"))!;
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationSkillsAuthority(
                out CharacterCreationSkillsAuthority authority));
            Assert.IsFalse(authority.IsAuthoritative);
            CollectionAssert.Contains(
                authority.Blockers.ToList(),
                CharacterCreationSkillsBlockers.SkillsSourceDrift);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Canonical_magician_attributes_confirm_and_cold_reopen_with_source_bound_grant()
    {
        string coreRoot = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(coreRoot, coreRoot, null));
        string workspaceRoot = CreateTempDirectory();
        try
        {
            var store = new FileWorkspaceStore(workspaceRoot);
            var id = new CharacterWorkspaceId("canonical-magician-attributes");
            string xml = $"<character><name>Magician</name><alias>Source-bound test</alias><metatype>Human</metatype>"
                + "<buildmethod>Priority</buildmethod><createdversion>5.225.0</createdversion><appversion>5.225.0</appversion>"
                + $"<created>false</created><karma>25</karma><nuyen>0</nuyen><settings>{SettingsId}</settings></character>";
            Assert.IsTrue(store.CreateWorkspaceDocument(id, new WorkspaceDocument(xml, RulesetDefaults.Sr5)).Success);
            var prerequisiteService = new CharacterCreationPrerequisiteService(
                store, new XmlCharacterFileQueries(new CharacterFileService()), resolver);
            CharacterCreationFoundationResult<CharacterCreationPrerequisiteState> loaded = prerequisiteService.Load(new(id));
            Assert.IsNotNull(loaded.Value, $"{loaded.Outcome}: {string.Join(",", loaded.Blockers)}");
            CharacterCreationPrerequisiteState state = loaded.Value;
            Assert.HasCount(0, state.Blockers);
            CharacterCreationPriorityHeritageOptionProjection human = state.Authority.Options
                .Single(o => o.CategoryId == CharacterCreationPriorityCategoryIds.Heritage && o.Rank == "E")
                .HeritageOptions.Single(h => h.MetatypeName == "Human" && h.MetavariantName is null);
            CharacterCreationPriorityTalentOptionProjection magician = state.Authority.Options
                .Single(o => o.CategoryId == CharacterCreationPriorityCategoryIds.Talent && o.Rank == "C")
                .TalentOptions.Single(t => t.Value == "Magician");
            Assert.AreEqual(3, magician.Magic);
            IReadOnlyDictionary<string, string> ranks = CharacterCreationPrerequisiteServiceTests.Assign("E", "C", "A", "B", "D");
            CharacterCreationPrerequisitePreview prerequisite = prerequisiteService.Preview(new(state.Binding, ranks)
            {
                HeritageSelectionId = human.SelectionId,
                TalentSelectionId = magician.SelectionId
            }).Value!;
            Assert.IsTrue(prerequisite.CanConfirm, string.Join(",", prerequisite.Blockers));
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success,
                prerequisiteService.Confirm(new(prerequisite.Binding, ranks, prerequisite.PreviewDigest, true)
                {
                    HeritageSelectionId = human.SelectionId,
                    TalentSelectionId = magician.SelectionId
                }).Outcome);

            var service = new CharacterCreationAttributesService(store, resolver);
            CharacterCreationAttributesState attributes = service.Load(new(id)).Value!;
            Assert.IsTrue(attributes.CanEdit, string.Join(",", attributes.Blockers));
            CharacterCreationAttributeAllocation[] allocations = [new("MAG", 1, 0)];
            CharacterCreationAttributesPreview preview = service.Preview(new(attributes.Binding, allocations)).Value!;
            Assert.IsTrue(preview.CanConfirm, string.Join(",", preview.Blockers));
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success,
                service.Confirm(new(preview.Binding, allocations, preview.PreviewDigest, true)).Outcome);
            WorkspaceStoredDocument saved = store.Get(id).Value!;

            var coldStore = new FileWorkspaceStore(workspaceRoot);
            var coldResolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(coreRoot, coreRoot, null));
            CharacterCreationAttributesState cold = new CharacterCreationAttributesService(coldStore, coldResolver)
                .Load(new(id)).Value!;
            Assert.IsTrue(cold.CanEdit, string.Join(",", cold.Blockers));
            Assert.IsNotNull(cold.PendingDraft);
            CharacterCreationAttributeProjection magic = cold.Attributes.Single(a => a.AttributeId == "MAG");
            Assert.AreEqual(3, magic.Minimum);
            Assert.AreEqual(4, magic.Current);
            Assert.AreEqual(6, magic.Maximum);
            Assert.AreEqual(1m, cold.SpecialPointBudget.Used);
            CollectionAssert.IsSubsetOf(magician.SourceAnchorIds.ToArray(), magic.SourceAnchorIds.ToArray());
            Assert.AreEqual(saved.ContentRevision, cold.Binding.ContentRevision);
            Assert.AreEqual(saved.Document.AuxiliaryStateDigest, cold.Binding.AuxiliaryStateDigest);
            Assert.AreEqual(xml, coldStore.Get(id).Value!.Document.Content);
        }
        finally
        {
            DeleteTempDirectory(workspaceRoot);
        }
    }

    [TestMethod]
    public void Canonical_disabled_negative_oni_does_not_block_enabled_human_service_path()
    {
        string coreRoot = FindCoreRoot();
        var overlays = new FileSystemContentOverlayCatalogService(coreRoot, coreRoot, null);
        var resolver = new FileSystemCharacterSourceDataResolver(overlays);
        string workspaceRoot = CreateTempDirectory();
        try
        {
            var store = new FileWorkspaceStore(workspaceRoot);
            var workspaceId = new CharacterWorkspaceId("canonical-priority-negative-oni");
            string characterXml = $"""
                                   <character>
                                     <name>Canonical Priority Runner</name>
                                     <alias>Human Path</alias>
                                     <metatype>Human</metatype>
                                     <buildmethod>Priority</buildmethod>
                                     <createdversion>5.225.0</createdversion>
                                     <appversion>5.225.0</appversion>
                                     <karma>25</karma>
                                     <nuyen>0</nuyen>
                                     <created>false</created>
                                     <settings>{SettingsId}</settings>
                                   </character>
                                   """;
            Assert.IsTrue(store.CreateWorkspaceDocument(
                workspaceId,
                new WorkspaceDocument(characterXml, RulesetDefaults.Sr5)).Success);
            var service = new CharacterCreationPrerequisiteService(
                store,
                new XmlCharacterFileQueries(new CharacterFileService()),
                resolver);

            CharacterCreationFoundationResult<CharacterCreationPrerequisiteState> loaded =
                service.Load(new CharacterCreationPrerequisiteLoadRequest(workspaceId));

            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, loaded.Outcome);
            CharacterCreationPrerequisiteState state = loaded.Value!;
            Assert.IsNotNull(state);
            Assert.HasCount(0, state.Blockers);
            Assert.IsTrue(state.Authority.IsAuthoritative, string.Join(",", state.Authority.Blockers));
            CollectionAssert.DoesNotContain(
                state.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);

            CharacterCreationPriorityOptionProjection heritageC = state.Authority.Options.Single(option =>
                option.CategoryId == CharacterCreationPriorityCategoryIds.Heritage
                && option.Rank == "C");
            CharacterCreationPriorityHeritageOptionProjection oni = heritageC.HeritageOptions.Single(option =>
                option.MetatypeName == "Ork" && option.MetavariantName == "Oni");
            CharacterCreationPriorityHeritageOptionProjection human = heritageC.HeritageOptions.Single(option =>
                option.MetatypeName == "Human" && option.MetavariantName is null);
            CharacterCreationPriorityTalentOptionProjection mundane = state.Authority.Options.Single(option =>
                    option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                    && option.Rank == "E")
                .TalentOptions.Single(option => option.Value == "Mundane");
            Assert.AreEqual(-4, oni.KarmaCost);
            Assert.IsFalse(oni.IsEnabled);
            CollectionAssert.Contains(
                oni.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.HeritageSelectionUnsupported);
            Assert.IsTrue(human.IsEnabled);
            Assert.HasCount(0, human.Blockers);
            Assert.IsTrue(mundane.IsEnabled);
            Assert.HasCount(0, mundane.Blockers);

            var assignments = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [CharacterCreationPriorityCategoryIds.Heritage] = "C",
                [CharacterCreationPriorityCategoryIds.Talent] = "E",
                [CharacterCreationPriorityCategoryIds.Attributes] = "A",
                [CharacterCreationPriorityCategoryIds.Skills] = "B",
                [CharacterCreationPriorityCategoryIds.Resources] = "D"
            };
            CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> humanResult =
                service.Preview(new CharacterCreationPrerequisitePreviewRequest(
                    state.Binding,
                    assignments)
                {
                    HeritageSelectionId = human.SelectionId,
                    TalentSelectionId = mundane.SelectionId
                });
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, humanResult.Outcome);
            Assert.IsTrue(humanResult.Value!.CanConfirm, string.Join(",", humanResult.Blockers));
            Assert.HasCount(0, humanResult.Value.Blockers);
            Assert.AreEqual(human.KarmaCost, humanResult.Value.CreationKarmaBudget.Used);
            Assert.IsTrue(humanResult.Value.CreationKarmaBudget.Used >= 0);

            CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> oniResult =
                service.Preview(new CharacterCreationPrerequisitePreviewRequest(
                    state.Binding,
                    assignments)
                {
                    HeritageSelectionId = oni.SelectionId,
                    TalentSelectionId = mundane.SelectionId
                });
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, oniResult.Outcome);
            CollectionAssert.Contains(
                oniResult.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.HeritageSelectionUnsupported);
            Assert.IsFalse(oniResult.Value!.CanConfirm);
            Assert.AreEqual(0m, oniResult.Value.CreationKarmaBudget.Used);
        }
        finally
        {
            DeleteTempDirectory(workspaceRoot);
        }
    }

    [TestMethod]
    public void Canonical_talent_grants_project_exact_active_skill_and_group_choice_authority()
    {
        string coreRoot = FindCoreRoot();
        ICharacterSourceDataContext context = CreateContext(
            coreRoot,
            $"<character><settings>{SettingsId}</settings></character>")!;

        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
            out CharacterCreationPrerequisiteAuthority authority));
        Assert.IsTrue(authority.IsAuthoritative, string.Join(",", authority.Blockers));
        Assert.IsTrue(CharacterCreationPrerequisiteAuthorityDigest.IsCanonical(
            authority.RawSkillsXmlDigest));
        Assert.IsTrue(CharacterCreationPrerequisiteAuthorityDigest.IsCanonical(
            authority.EffectiveSkillsInputsDigest));

        CharacterCreationPriorityTalentOptionProjection magician = authority.Options.Single(option =>
                option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                && option.Rank == "A")
            .TalentOptions.Single(option => option.Value == "Magician");
        CharacterCreationTalentActiveSkillGrantProjection magicGrant = magician.ActiveSkillGrant!;
        Assert.AreEqual(2, magicGrant.Quantity);
        Assert.AreEqual(5, magicGrant.BaseRating);
        Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.Magic, magicGrant.SkillType);
        Assert.IsTrue(magicGrant.IsSupported, string.Join(",", magicGrant.Blockers));
        Assert.AreNotEqual(0, magicGrant.Options.Count);
        Assert.IsTrue(magicGrant.Options.All(option => option.Category is
            "Magical Active" or "Pseudo-Magical Active"));
        Assert.IsTrue(magicGrant.Options.Any(option => option.Category == "Pseudo-Magical Active"));
        Assert.IsTrue(magicGrant.Options.All(option => Guid.TryParseExact(
            option.SourceId,
            "D",
            out _)));
        Assert.IsTrue(magicGrant.Options.All(option =>
            CharacterCreationPrerequisiteAuthorityDigest.EqualsFixedTime(
                option.SkillsSourceDigest,
                authority.EffectiveSkillsInputsDigest)));

        CharacterCreationPriorityTalentOptionProjection technomancer = authority.Options.Single(option =>
                option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                && option.Rank == "A")
            .TalentOptions.Single(option => option.Value == "Technomancer");
        CharacterCreationTalentActiveSkillGrantProjection resonanceGrant =
            technomancer.ActiveSkillGrant!;
        Assert.IsTrue(resonanceGrant.Options.All(option => option.Category == "Resonance Active"
            || option.SkillGroup is "Cracking" or "Electronics"));
        Assert.IsTrue(resonanceGrant.Options.Any(option => option.Category != "Resonance Active"
            && (option.SkillGroup is "Cracking" or "Electronics")));
        Assert.AreEqual(3, resonanceGrant.Quantity);

        CharacterCreationPriorityTalentOptionProjection artificialIntelligence = authority.Options
            .Single(option => option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                              && option.Rank == "B")
            .TalentOptions.Single(option => option.Value == "A.I.");
        CharacterCreationTalentActiveSkillGrantProjection matrixGrant =
            artificialIntelligence.ActiveSkillGrant!;
        Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.Matrix, matrixGrant.SkillType);
        Assert.IsTrue(matrixGrant.IsSupported, string.Join(",", matrixGrant.Blockers));
        Assert.IsTrue(matrixGrant.Options.Count > 0);
        Assert.IsTrue(matrixGrant.Options.All(option => option.SkillGroup is
            "Cracking" or "Electronics"));

        CharacterCreationPriorityTalentOptionProjection adept = authority.Options.Single(option =>
                option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                && option.Rank == "B")
            .TalentOptions.Single(option => option.Value == "Adept");
        CharacterCreationTalentActiveSkillChoiceProjection[] exoticOptions = adept.ActiveSkillGrant!
            .Options.Where(option => option.IsExotic).ToArray();
        Assert.IsTrue(adept.IsEnabled, string.Join(",", adept.Blockers));
        Assert.IsTrue(exoticOptions.Length > 0);
        Assert.IsTrue(exoticOptions.All(option => !option.IsEnabled
            && option.Blockers.SequenceEqual(
                [CharacterCreationPrerequisiteBlockers
                    .TalentExoticSkillSpecializationRequired],
                StringComparer.Ordinal)));

        CharacterCreationPriorityTalentOptionProjection explorer = authority.Options.Single(option =>
                option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                && option.Rank == "C")
            .TalentOptions.Single(option => option.Value == "Explorer");
        CharacterCreationTalentActiveSkillGrantProjection specificGrant =
            explorer.ActiveSkillGrant!;
        Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.Specific, specificGrant.SkillType);
        Assert.IsTrue(specificGrant.IsSupported, string.Join(",", specificGrant.Blockers));
        CollectionAssert.AreEqual(
            new[] { "Arcana", "Assensing", "Astral Combat" },
            specificGrant.SpecificSkillChoiceNames.ToArray());
        CollectionAssert.AreEqual(
            specificGrant.SpecificSkillChoiceNames.ToArray(),
            specificGrant.Options.Select(option => option.CanonicalName).ToArray());

        CharacterCreationPriorityTalentOptionProjection adeptXPath = authority.Options.Single(option =>
                option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                && option.Rank == "C")
            .TalentOptions.Single(option => option.Value == "Adept");
        CharacterCreationTalentActiveSkillGrantProjection xpathGrant =
            adeptXPath.ActiveSkillGrant!;
        Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.XPath, xpathGrant.SkillType);
        Assert.AreEqual(
            CharacterCreationTalentSkillGrantTypes.PinnedXPathPredicate,
            xpathGrant.SkillTypeQuery);
        Assert.IsTrue(xpathGrant.IsSupported, string.Join(",", xpathGrant.Blockers));
        Assert.IsTrue(xpathGrant.Options.Count > 0);
        Assert.IsTrue(xpathGrant.Options.All(option => option.Attribute is not ("RES" or "DEP")
            && (option.Category != "Magical Active" || string.IsNullOrEmpty(option.SkillGroup))));

        CharacterCreationPriorityTalentOptionProjection aspected = authority.Options.Single(option =>
                option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                && option.Rank == "B")
            .TalentOptions.Single(option => option.Value == "Aspected Magician");
        CharacterCreationTalentSkillGroupGrantProjection groupGrant = aspected.SkillGroupGrant!;
        Assert.IsTrue(aspected.IsEnabled, string.Join(",", aspected.Blockers));
        Assert.AreEqual(1, groupGrant.Quantity);
        Assert.AreEqual(4, groupGrant.BaseRating);
        Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.Grouped, groupGrant.SkillGroupType);
        Assert.AreEqual(string.Empty, groupGrant.CompatibilityMarker);
        Assert.IsTrue(groupGrant.IsSupported, string.Join(",", groupGrant.Blockers));
        CollectionAssert.AreEqual(
            new[] { "Conjuring", "Enchanting", "Sorcery" },
            groupGrant.Options.Select(option => option.CanonicalName).ToArray());
        CollectionAssert.AreEqual(
            new[] { "Conjuring", "Enchanting", "Sorcery" },
            groupGrant.RequestedGroupNames.ToArray());
        Assert.IsTrue(groupGrant.Options.All(option =>
            option.SelectionId.StartsWith("skill-group:", StringComparison.Ordinal)
            && option.MemberSkillSourceIds.Count > 0
            && CharacterCreationPrerequisiteAuthorityDigest.IsCanonical(option.GroupDigest)));

        CharacterCreationPriorityTalentOptionProjection aspectedD = authority.Options.Single(option =>
                option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                && option.Rank == "D")
            .TalentOptions.Single(option => option.Value == "Aspected Magician");
        Assert.AreEqual(0, aspectedD.SkillGroupGrant!.BaseRating);
        Assert.AreEqual(1, aspectedD.SkillGroupGrant.Quantity);
        Assert.IsTrue(aspectedD.SkillGroupGrant.IsSupported, string.Join(",", aspectedD.SkillGroupGrant.Blockers));
        Assert.IsTrue(aspectedD.IsEnabled, string.Join(",", aspectedD.Blockers));
        CollectionAssert.AreEqual(new[] { "Conjuring", "Enchanting", "Sorcery" },
            aspectedD.SkillGroupGrant.Options.Select(option => option.CanonicalName).ToArray());
        Assert.IsFalse(artificialIntelligence.IsEnabled,
            "A selection-only group must not enable the unsupported Depth ledger.");
        Assert.IsFalse(explorer.IsEnabled,
            "A selection-only group must not enable other unsupported Talent families.");
    }

    [TestMethod]
    public void Canonical_talent_corpus_projects_every_child_with_exact_branch_and_option_order()
    {
        string coreRoot = FindCoreRoot();
        ICharacterSourceDataContext context = CreateContext(
            coreRoot,
            $"<character><settings>{SettingsId}</settings></character>")!;
        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
            out CharacterCreationPrerequisiteAuthority authority));
        Assert.IsTrue(authority.IsAuthoritative, string.Join(",", authority.Blockers));

        XDocument priorities = XDocument.Load(
            Path.Combine(coreRoot, "Chummer", "data", "priorities.xml"),
            LoadOptions.PreserveWhitespace);
        XDocument skillsDocument = XDocument.Load(Path.Combine(coreRoot, "Chummer", "data",
            "skills.xml"));
        (string Id, string Name, string Attribute, string Category, string? Group, bool Exotic)[]
            skills = skillsDocument.Root!.Element("skills")!.Elements("skill")
                .Select(skill =>
                {
                    string[] names = skill.Elements("name").Select(node => node.Value)
                        .Distinct(StringComparer.Ordinal).ToArray();
                    Assert.HasCount(1, names);
                    string? group = skill.Element("skillgroup")?.Value;
                    if (string.IsNullOrEmpty(group))
                        group = null;
                    return (
                        Id: skill.Element("id")!.Value,
                        Name: names[0],
                        Attribute: skill.Element("attribute")?.Value ?? string.Empty,
                        Category: skill.Element("category")!.Value,
                        Group: group,
                        Exotic: bool.TryParse(skill.Element("exotic")?.Value, out bool exotic)
                                && exotic);
                })
                .ToArray();
        (string Name, string[] Members)[] groups = skillsDocument.Root!.Element("skillgroups")!
            .Elements("name")
            .Select(node => (
                Name: node.Value,
                Members: skills.Where(skill => string.Equals(
                        skill.Group,
                        node.Value,
                        StringComparison.Ordinal))
                    .Select(skill => skill.Id)
                    .OrderBy(id => id, StringComparer.Ordinal)
                    .ToArray()))
            .Where(group => group.Members.Length > 0)
            .OrderBy(group => group.Name, StringComparer.Ordinal)
            .ToArray();

        XElement[] rawRows = priorities.Root!.Element("priorities")!.Elements("priority")
            .Where(row => string.Equals(
                row.Element("category")?.Value,
                "Talent",
                StringComparison.Ordinal))
            .ToArray();
        CharacterCreationPriorityOptionProjection[] projectedRows = authority.Options
            .Where(option => option.CategoryId == CharacterCreationPriorityCategoryIds.Talent)
            .ToArray();
        Assert.AreEqual(rawRows.Length, projectedRows.Length,
            "Every current-corpus Talent priority row must be represented.");

        foreach (XElement rawRow in rawRows)
        {
            string sourceId = rawRow.Element("id")!.Value;
            CharacterCreationPriorityOptionProjection projectedRow = projectedRows.Single(option =>
                option.SourceId == sourceId);
            XElement[] rawTalents = rawRow.Element("talents")!.Elements("talent").ToArray();
            Assert.AreEqual(rawTalents.Length, projectedRow.TalentOptions.Count);
            for (int index = 0; index < rawTalents.Length; index++)
            {
                XElement rawTalent = rawTalents[index];
                CharacterCreationPriorityTalentOptionProjection projected =
                    projectedRow.TalentOptions[index];
                Assert.AreEqual(rawTalent.Element("name")!.Value, projected.Name);
                Assert.AreEqual(rawTalent.Element("value")!.Value, projected.Value);
                string rawTalentNode = rawTalent.ToString(SaveOptions.DisableFormatting);
                Assert.AreEqual(rawTalentNode, projected.RawTalentNode);
                Assert.AreEqual(
                    CharacterCreationTalentGrantAuthorityDigest.ComputeRawTalentNode(rawTalentNode),
                    projected.PriorityChildNodeDigest);

                XElement? quantityNode = rawTalent.Element("skillqty")
                                         ?? rawTalent.Element("skillgroupqty");
                bool hasPrompt = int.TryParse(quantityNode?.Value, out int sourceQuantity)
                                 && sourceQuantity > 0;
                if (!hasPrompt)
                {
                    Assert.IsNull(projected.ActiveSkillGrant);
                    Assert.IsNull(projected.SkillGroupGrant);
                    continue;
                }
                XElement? typeNode = rawTalent.Element("skilltype")
                                     ?? rawTalent.Element("skillgrouptype");
                string rawSkillType = typeNode?.Value ?? string.Empty;
                string selectorTypeSource = rawTalent.Element("skilltype") is not null
                    ? CharacterCreationTalentGrantSelectorTypeSources.SkillType
                    : rawTalent.Element("skillgrouptype") is not null
                        ? CharacterCreationTalentGrantSelectorTypeSources.SkillGroupType
                        : CharacterCreationTalentGrantSelectorTypeSources.Missing;
                string skillType = CharacterCreationTalentSkillGrantTypes
                    .NormalizeLegacySelectorType(rawSkillType, selectorTypeSource);
                string rawQuery = typeNode?.Attribute("xpath")?.Value ?? string.Empty;
                string query = skillType == CharacterCreationTalentSkillGrantTypes.XPath
                    ? rawQuery
                    : string.Empty;
                bool groupPicker = skillType is
                    CharacterCreationTalentSkillGrantTypes.Grouped
                    or CharacterCreationTalentSkillGrantTypes.Choices;
                bool usesSkillValue = int.TryParse(
                                          rawTalent.Element("skillval")?.Value,
                                          out int effectiveRating)
                                      && effectiveRating >= 0;
                if (!usesSkillValue)
                {
                    Assert.IsTrue(int.TryParse(
                        rawTalent.Element("skillgroupval")?.Value,
                        out effectiveRating));
                    Assert.IsTrue(effectiveRating >= 0);
                }
                string improvementKind = usesSkillValue
                    ? CharacterCreationTalentGrantImprovementKinds.SkillBase
                    : CharacterCreationTalentGrantImprovementKinds.SkillGroupBase;
                if (!groupPicker)
                {

                    CharacterCreationTalentActiveSkillGrantProjection grant =
                        projected.ActiveSkillGrant!;
                    Assert.IsNull(projected.SkillGroupGrant);
                    int quantity = Math.Min(
                        sourceQuantity,
                        CharacterCreationTalentSkillGrantTypes.MaximumPromptSlots);
                    Assert.AreEqual(quantity, grant.Quantity);
                    Assert.AreEqual(effectiveRating, grant.BaseRating);
                    Assert.AreEqual(improvementKind, grant.ImprovementKind);
                    Assert.AreEqual(skillType, grant.SkillType);
                    Assert.AreEqual(rawSkillType, grant.RawSelectorType);
                    Assert.AreEqual(selectorTypeSource, grant.SelectorTypeSource);
                    Assert.AreEqual(rawQuery, grant.RawSelectorTypeQuery);
                    Assert.AreEqual(query, grant.SkillTypeQuery);
                    string[] specificNames = skillType ==
                                             CharacterCreationTalentSkillGrantTypes.Specific
                        ? rawTalent.Element("skillchoices")?.Elements("skill")
                            .Select(node => node.Value).ToArray() ?? []
                        : [];
                    CollectionAssert.AreEqual(
                        specificNames,
                        grant.SpecificSkillChoiceNames.ToArray());

                    IEnumerable<(string Id, string Name, string Attribute, string Category,
                        string? Group, bool Exotic)> candidates = skillType switch
                    {
                        CharacterCreationTalentSkillGrantTypes.Active
                            or CharacterCreationTalentSkillGrantTypes.Default => skills,
                        CharacterCreationTalentSkillGrantTypes.Magic => skills.Where(skill =>
                            skill.Category is "Magical Active" or "Pseudo-Magical Active"),
                        CharacterCreationTalentSkillGrantTypes.Resonance => skills.Where(skill =>
                            skill.Category == "Resonance Active"
                            || skill.Group is "Cracking" or "Electronics"),
                        CharacterCreationTalentSkillGrantTypes.Matrix => skills.Where(skill =>
                            skill.Group is "Cracking" or "Electronics"),
                        CharacterCreationTalentSkillGrantTypes.Specific when specificNames.Length == 0
                            => skills,
                        CharacterCreationTalentSkillGrantTypes.Specific => specificNames.Select(name =>
                            skills.Single(skill => skill.Name == name)),
                        CharacterCreationTalentSkillGrantTypes.XPath when string.Equals(
                            query,
                            CharacterCreationTalentSkillGrantTypes.PinnedXPathPredicate,
                            StringComparison.Ordinal) => skills.Where(skill =>
                            skill.Attribute is not ("RES" or "DEP")
                            && (skill.Category != "Magical Active"
                                || string.IsNullOrEmpty(skill.Group))),
                        _ => []
                    };
                    (string Id, string Name, string Attribute, string Category, string? Group,
                        bool Exotic)[] expected = skillType ==
                                                  CharacterCreationTalentSkillGrantTypes.Specific
                                                  && specificNames.Length > 0
                        ? candidates.ToArray()
                        : candidates.OrderBy(skill => skill.Name, StringComparer.Ordinal)
                            .ThenBy(skill => skill.Id, StringComparer.Ordinal)
                            .ToArray();
                    CollectionAssert.AreEqual(
                        expected.Select(skill => skill.Id).ToArray(),
                        grant.Options.Select(option => option.SelectionId).ToArray(),
                        $"Active option identity/order drift for {projected.Name}.");
                    for (int optionIndex = 0; optionIndex < expected.Length; optionIndex++)
                    {
                        Assert.AreEqual(expected[optionIndex].Name,
                            grant.Options[optionIndex].CanonicalName);
                        Assert.AreEqual(expected[optionIndex].Attribute,
                            grant.Options[optionIndex].Attribute);
                        Assert.AreEqual(expected[optionIndex].Category,
                            grant.Options[optionIndex].Category);
                        Assert.AreEqual(expected[optionIndex].Group,
                            grant.Options[optionIndex].SkillGroup);
                        Assert.AreEqual(expected[optionIndex].Exotic,
                            grant.Options[optionIndex].IsExotic);
                        Assert.AreEqual(!expected[optionIndex].Exotic,
                            grant.Options[optionIndex].IsEnabled);
                    }
                    bool supportedSkillType = skillType switch
                    {
                        CharacterCreationTalentSkillGrantTypes.Active
                            or CharacterCreationTalentSkillGrantTypes.Default
                            or CharacterCreationTalentSkillGrantTypes.Magic
                            or CharacterCreationTalentSkillGrantTypes.Resonance
                            or CharacterCreationTalentSkillGrantTypes.Matrix
                            or CharacterCreationTalentSkillGrantTypes.Specific => true,
                        CharacterCreationTalentSkillGrantTypes.XPath => string.Equals(
                            query,
                            CharacterCreationTalentSkillGrantTypes.PinnedXPathPredicate,
                            StringComparison.Ordinal),
                        _ => false
                    };
                    Assert.AreEqual(
                        supportedSkillType
                        && expected.Count(skill => !skill.Exotic) >= quantity,
                        grant.IsSupported,
                        $"Active support-state drift for {projected.Name}.");
                    continue;
                }

                CharacterCreationTalentSkillGroupGrantProjection groupGrant =
                    projected.SkillGroupGrant!;
                Assert.IsNull(projected.ActiveSkillGrant);
                int groupQuantity = Math.Min(
                    sourceQuantity,
                    CharacterCreationTalentSkillGrantTypes.MaximumPromptSlots);
                Assert.AreEqual(groupQuantity, groupGrant.Quantity);
                Assert.AreEqual(effectiveRating, groupGrant.BaseRating);
                Assert.AreEqual(improvementKind, groupGrant.ImprovementKind);
                Assert.AreEqual(rawSkillType, groupGrant.RawSelectorType);
                Assert.AreEqual(selectorTypeSource, groupGrant.SelectorTypeSource);
                Assert.AreEqual(rawQuery, groupGrant.RawSelectorTypeQuery);
                string groupType = skillType;
                Assert.AreEqual(groupType, groupGrant.SkillGroupType);
                Assert.AreEqual(
                    groupType == CharacterCreationTalentSkillGrantTypes.Choices
                        ? CharacterCreationTalentSkillGrantTypes.GroupChoiceAliasCompatibility
                        : string.Empty,
                    groupGrant.CompatibilityMarker);
                string[] requestedNames = rawTalent.Element("skillgroupchoices")?
                    .Elements("skillgroup").Select(node => node.Value).ToArray() ?? [];
                CollectionAssert.AreEqual(requestedNames, groupGrant.RequestedGroupNames.ToArray());
                bool supportedGroupType = groupType is
                    CharacterCreationTalentSkillGrantTypes.Grouped
                    or CharacterCreationTalentSkillGrantTypes.Choices;
                (string Name, string[] Members)[] expectedGroups = requestedNames.Length == 0
                                                                   && supportedGroupType
                    ? groups
                    : requestedNames.Select(name => groups.Single(group => group.Name == name))
                        .ToArray();
                CollectionAssert.AreEqual(
                    expectedGroups.Select(group => CharacterCreationTalentGrantAuthorityDigest
                            .ComputeSkillGroupSelectionId(
                                CharacterCreationTalentGrantAuthorityDigest.ComputeSkillGroup(
                                    authority.EffectiveSkillsInputsDigest,
                                    group.Name,
                                    group.Members)))
                        .ToArray(),
                    groupGrant.Options.Select(option => option.SelectionId).ToArray(),
                    $"Group option identity/order drift for {projected.Name}.");
                for (int groupIndex = 0; groupIndex < expectedGroups.Length; groupIndex++)
                {
                    Assert.AreEqual(expectedGroups[groupIndex].Name,
                        groupGrant.Options[groupIndex].CanonicalName);
                    CollectionAssert.AreEqual(
                        expectedGroups[groupIndex].Members,
                        groupGrant.Options[groupIndex].MemberSkillSourceIds.ToArray());
                }
                Assert.AreEqual(
                    supportedGroupType && expectedGroups.Length >= groupQuantity,
                    groupGrant.IsSupported,
                    $"Group support-state drift for {projected.Name}.");
            }
        }
    }

    [TestMethod]
    public void Canonical_sum_to_ten_and_improved_profiles_project_exact_weights_and_targets()
    {
        string coreRoot = FindCoreRoot();
        ICharacterSourceDataContext standard = CreateContext(
            coreRoot,
            $"<character><settings>{CanonicalSumToTenSettingsId}</settings></character>")!;
        Assert.IsTrue(standard.TryResolveCreationPrerequisiteAuthority(
            out CharacterCreationPrerequisiteAuthority standardAuthority));
        Assert.IsTrue(standardAuthority.IsAuthoritative,
            string.Join(",", standardAuthority.Blockers));
        Assert.AreEqual(10, standardAuthority.SumToTenTarget);
        Assert.AreEqual(4, standardAuthority.RankWeights.Single(weight => weight.Rank == "A").Value);
        Assert.AreEqual(3, standardAuthority.RankWeights.Single(weight => weight.Rank == "B").Value);

        ICharacterSourceDataContext improved = CreateContext(
            coreRoot,
            $"<character><settings>{CanonicalImprovedSumToTenSettingsId}</settings>"
            + "<customdatadirectorynames><directoryname>Sum-to-Ten Improved</directoryname>"
            + "</customdatadirectorynames></character>")!;
        Assert.IsTrue(improved.TryResolveCreationPrerequisiteAuthority(
            out CharacterCreationPrerequisiteAuthority improvedAuthority));
        Assert.IsTrue(improvedAuthority.IsAuthoritative,
            string.Join(",", improvedAuthority.Blockers));
        Assert.AreEqual(14, improvedAuthority.SumToTenTarget);
        Assert.AreEqual(7, improvedAuthority.RankWeights.Single(weight => weight.Rank == "A").Value);
        Assert.AreEqual(4, improvedAuthority.RankWeights.Single(weight => weight.Rank == "B").Value);
        Assert.AreNotEqual(
            standardAuthority.SelectedPriorityCustomDataInputsDigest,
            improvedAuthority.SelectedPriorityCustomDataInputsDigest);
    }

    [TestMethod]
    public void Priority_authority_detects_source_drift_and_rejects_row_mutating_custom_data()
    {
        string root = CreateTempDirectory();
        try
        {
            const string customSetting =
                "<customdatadirectoryname><directoryname>Unsafe Priority</directoryname>"
                + "<order>0</order><enabled>True</enabled></customdatadirectoryname>";
            WriteBaseContent(
                root,
                customSetting,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            string customRoot = Path.Combine(root, "customdata", "Unsafe Priority");
            Directory.CreateDirectory(customRoot);
            File.WriteAllText(
                Path.Combine(customRoot, "amend_priorities.xml"),
                "<chummer><priorities amendoperation=\"replace\" /></chummer>");
            ICharacterSourceDataContext context = CreateContext(
                root,
                CharacterXml(
                    "<customdatadirectorynames><directoryname>Unsafe Priority</directoryname>"
                    + "</customdatadirectorynames>"))!;

            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority unsupported));
            Assert.IsFalse(unsupported.IsAuthoritative);
            CollectionAssert.Contains(
                unsupported.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.PriorityCustomDataUnsupported);

            File.Delete(Path.Combine(customRoot, "amend_priorities.xml"));
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority drifted));
            Assert.IsFalse(drifted.IsAuthoritative);
            CollectionAssert.Contains(
                drifted.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Talent_skill_authority_detects_effective_skills_source_drift()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority initial));
            Assert.IsTrue(initial.IsAuthoritative, string.Join(",", initial.Blockers));

            File.AppendAllText(Path.Combine(root, "data", "skills.xml"), "\n");
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority drifted));
            Assert.IsFalse(drifted.IsAuthoritative);
            CollectionAssert.Contains(
                drifted.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Talent_skill_authority_projects_case_insensitive_current_and_legacy_choice_rules()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            const string pinnedXPath =
                "not(attribute = 'RES' or attribute = 'DEP') and "
                + "(not(category = 'Magical Active') or skillgroup = '' or not(skillgroup))";
            string talentXml =
                "<talents>"
                + TalentGrant("Mixed", "<skillqty>1</skillqty><skillval>2</skillval>"
                    + "<skilltype>MaGiC</skilltype><skillgroupchoices><skillgroup>Sorcery"
                    + "</skillgroup></skillgroupchoices><skillgroupqty>1</skillgroupqty>"
                    + "<skillgroupval>2</skillgroupval><skillgrouptype>grouped</skillgrouptype>")
                + TalentGrant("Hybrid Active Type", "<skilltype>magic</skilltype>"
                    + "<skillgroupqty>1</skillgroupqty><skillgroupval>2</skillgroupval>"
                    + "<skillgrouptype>grouped</skillgrouptype>")
                + TalentGrant("Hybrid Active Value", "<skillval>3</skillval>"
                    + "<skillgroupqty>1</skillgroupqty><skillgroupval>2</skillgroupval>"
                    + "<skillgrouptype>grouped</skillgrouptype>"
                    + "<skillgroupchoices><skillgroup>Sorcery</skillgroup></skillgroupchoices>")
                + TalentGrant("Hybrid Skill Choices", "<skillchoices><skill>Arcana</skill>"
                    + "</skillchoices><skillgroupqty>1</skillgroupqty>"
                    + "<skillgroupval>2</skillgroupval><skillgrouptype>grouped</skillgrouptype>"
                    + "<skillgroupchoices><skillgroup>Sorcery</skillgroup></skillgroupchoices>")
                + TalentGrant("Hybrid Active Quantity", "<skillqty>1</skillqty>"
                    + "<skillgroupqty>2</skillgroupqty><skillgroupval>2</skillgroupval>"
                    + "<skillgrouptype>grouped</skillgrouptype>"
                    + "<skillgroupchoices><skillgroup>Sorcery</skillgroup></skillgroupchoices>")
                + TalentGrant("Hybrid Invalid Active Value", "<skillqty>1</skillqty>"
                    + "<skillval>not-a-number</skillval><skillgroupval>5</skillgroupval>"
                    + "<skilltype>magic</skilltype>")
                + TalentGrant("Whitespace Negative Numeric", "<skillqty> 1 </skillqty>"
                    + "<skillval> -2 </skillval><skilltype>active</skilltype>")
                + TalentGrant("Resonance", "<skillqty>3</skillqty><skillval>2</skillval>"
                    + "<skilltype>ReSoNaNcE</skilltype>")
                + TalentGrant("Matrix", "<skillqty>2</skillqty><skillval>2</skillval>"
                    + "<skilltype>MaTrIx</skilltype>")
                + TalentGrant("Specific", "<skillchoices><skill>Arcana</skill>"
                    + "<skill>Assensing</skill></skillchoices><skillqty>2</skillqty>"
                    + "<skillval>3</skillval><skilltype>SpEcIfIc</skilltype>")
                + TalentGrant("Empty Specific", "<skillchoices/><skillqty>1</skillqty>"
                    + "<skillval>3</skillval><skilltype>specific</skilltype>")
                + TalentGrant("XPath", "<skillqty>1</skillqty><skillval>2</skillval>"
                    + $"<skilltype xpath=\"{pinnedXPath}\">XpAtH</skilltype>")
                + TalentGrant("Unknown XPath", "<skillqty>1</skillqty><skillval>2</skillval>"
                    + "<skilltype xpath=\"category = 'Combat Active'\">xpath</skilltype>")
                + TalentGrant("Empty XPath", "<skillqty>1</skillqty><skillval>2</skillval>"
                    + "<skilltype xpath=\"\">xpath</skilltype>")
                + TalentGrant("Whitespace XPath", "<skillqty>1</skillqty><skillval>2</skillval>"
                    + "<skilltype xpath=\" \" >xpath</skilltype>")
                + TalentGrant("Outer XPath", "<skillqty>1</skillqty><skillval>2</skillval>"
                    + "<skilltype xpath=\" category = 'Combat Active' \" >xpath</skilltype>")
                + TalentGrant("Default", "<skillqty>1</skillqty><skillval>2</skillval>"
                    + "<skilltype>DeFaUlT</skilltype>")
                + TalentGrant("Missing Type", "<skillchoices><skill>Arcana</skill></skillchoices>"
                    + "<skillqty>1</skillqty><skillval>2</skillval>")
                + TalentGrant("Clamped Active", "<skillqty>4</skillqty><skillval>2</skillval>"
                    + "<skilltype>active</skilltype>")
                + TalentGrant("Unknown Active", "<skillqty>1</skillqty><skillval>2</skillval>"
                    + "<skilltype>unknown</skilltype>")
                + TalentGrant("Unknown Attr Default", "<skillqty>1</skillqty><skillval>2</skillval>"
                    + "<skilltype xpath=\"category = 'Combat Active'\">unknown</skilltype>")
                + TalentGrant("Empty Attr Default", "<skillqty>1</skillqty><skillval>2</skillval>"
                    + "<skilltype xpath=\"\">unknown</skilltype>")
                + TalentGrant("Whitespace Attr Default", "<skillqty>1</skillqty><skillval>2</skillval>"
                    + "<skilltype xpath=\" \" >unknown</skilltype>")
                + TalentGrant("Outer Attr Default", "<skillqty>1</skillqty><skillval>2</skillval>"
                    + "<skilltype xpath=\" category = 'Combat Active' \" >unknown</skilltype>")
                + TalentGrant("Primary Choices", "<skillqty>1</skillqty><skillval>2</skillval>"
                    + "<skilltype>choices</skilltype><skillgroupchoices>"
                    + "<skillgroup>Sorcery</skillgroup></skillgroupchoices>")
                + TalentGrant("Empty Type", "<skillqty>1</skillqty><skillval>2</skillval>"
                    + "<skilltype></skilltype>")
                + TalentGrant("Whitespace Type", "<skillqty>1</skillqty><skillval>2</skillval>"
                    + "<skilltype> </skilltype>")
                + string.Concat(new[]
                {
                    (Name: "Zero Active", Quantity: "0"),
                    (Name: "Negative Active", Quantity: "-1"),
                    (Name: "Empty Active", Quantity: string.Empty),
                    (Name: "Unparseable Active", Quantity: "not-a-number")
                }.Select(item => TalentGrant(
                    item.Name,
                    $"<skillqty>{item.Quantity}</skillqty><skillval>2</skillval>"
                    + "<skilltype>active</skilltype><skillgroupchoices><skillgroup>Sorcery"
                    + "</skillgroup></skillgroupchoices><skillgroupqty>1</skillgroupqty>"
                    + "<skillgroupval>2</skillgroupval><skillgrouptype>grouped</skillgrouptype>")))
                + TalentGrant("Legacy Choices", "<skillgroupchoices><skillgroup>Sorcery"
                    + "</skillgroup></skillgroupchoices><skillgroupqty>1</skillgroupqty>"
                    + "<skillgroupval>2</skillgroupval><skillgrouptype>ChOiCeS</skillgrouptype>")
                + TalentGrant("Grouped", "<skillgroupchoices><skillgroup>Sorcery"
                    + "</skillgroup></skillgroupchoices><skillgroupqty>1</skillgroupqty>"
                    + "<skillgroupval>2</skillgroupval><skillgrouptype>GrOuPeD</skillgrouptype>")
                + TalentGrant("Empty Grouped", "<skillgroupchoices/><skillgroupqty>1"
                    + "</skillgroupqty><skillgroupval>2</skillgroupval>"
                    + "<skillgrouptype>grouped</skillgrouptype>")
                + TalentGrant("Clamped Grouped", "<skillgroupchoices/><skillgroupqty>4"
                    + "</skillgroupqty><skillgroupval>2</skillgroupval>"
                    + "<skillgrouptype>grouped</skillgrouptype>")
                + string.Concat(new[]
                {
                    (Name: "Zero Group", Quantity: "0"),
                    (Name: "Negative Group", Quantity: "-1"),
                    (Name: "Unparseable Group", Quantity: "not-a-number")
                }.Select(item => TalentGrant(
                    item.Name,
                    $"<skillgroupqty>{item.Quantity}</skillgroupqty>"
                    + "<skillgroupval>2</skillgroupval><skillgrouptype>grouped</skillgrouptype>")))
                + TalentGrant("Unknown Group", "<skillgroupchoices><skillgroup>Sorcery"
                    + "</skillgroup></skillgroupchoices><skillgroupqty>1</skillgroupqty>"
                    + "<skillgroupval>2</skillgroupval><skillgrouptype>unknown</skillgrouptype>")
                + "</talents>";
            WritePriorityFixture(root, talentXml);
            File.WriteAllText(
                Path.Combine(root, "data", "skills.xml"),
                "<chummer><skillgroups><name>Sorcery</name><name>Cracking</name>"
                + "<name>Electronics</name></skillgroups><skills>"
                + Skill("11111111-1111-1111-1111-111111111111", "Spellcasting", "MAG",
                    "Magical Active", "Sorcery", "DISABLED")
                + Skill("22222222-2222-2222-2222-222222222222", "Arcana", "LOG",
                    "Pseudo-Magical Active", null, "DISABLED")
                + Skill("33333333-3333-3333-3333-333333333333", "Assensing", "INT",
                    "Magical Active", null, "SR5")
                + Skill("44444444-4444-4444-4444-444444444444", "Cybercombat", "LOG",
                    "Technical Active", "Cracking", "DISABLED")
                + Skill("55555555-5555-5555-5555-555555555555", "Computer", "LOG",
                    "Technical Active", "Electronics", "DISABLED")
                + Skill("66666666-6666-6666-6666-666666666666", "Compiling", "RES",
                    "Resonance Active", null, "SR5")
                + Skill("77777777-7777-7777-7777-777777777777", "Pistols", "AGI",
                    "Combat Active", null, "SR5")
                + "</skills></chummer>");

            ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority authority));
            Assert.IsTrue(authority.IsAuthoritative, string.Join(",", authority.Blockers));
            CharacterCreationPriorityTalentOptionProjection[] talents = authority.Options
                .First(option => option.CategoryId == CharacterCreationPriorityCategoryIds.Talent)
                .TalentOptions.ToArray();

            CharacterCreationPriorityTalentOptionProjection mixed = talents.Single(talent =>
                talent.Value == "Mixed");
            Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.Magic,
                mixed.ActiveSkillGrant!.SkillType);
            Assert.IsNull(mixed.SkillGroupGrant, "Active skill fields take branch precedence.");
            Assert.IsTrue(mixed.ActiveSkillGrant.Options.Any(option =>
                option.CanonicalName == "Arcana"), "Talent prompts do not apply BookXPath.");

            CharacterCreationPriorityTalentOptionProjection hybridActiveType = talents.Single(
                talent => talent.Value == "Hybrid Active Type");
            Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.Magic,
                hybridActiveType.ActiveSkillGrant!.SkillType);
            Assert.AreEqual(CharacterCreationTalentGrantImprovementKinds.SkillGroupBase,
                hybridActiveType.ActiveSkillGrant.ImprovementKind,
                "The active selector retains the group-value improvement kind.");
            Assert.IsNull(hybridActiveType.SkillGroupGrant);

            CharacterCreationTalentSkillGroupGrantProjection hybridActiveValue = talents.Single(
                talent => talent.Value == "Hybrid Active Value").SkillGroupGrant!;
            Assert.AreEqual(3, hybridActiveValue.BaseRating,
                "skillval takes precedence over skillgroupval in the one effective lane.");
            Assert.AreEqual(CharacterCreationTalentGrantImprovementKinds.SkillBase,
                hybridActiveValue.ImprovementKind,
                "The group selector retains the active-value improvement kind.");

            CharacterCreationPriorityTalentOptionProjection hybridSkillChoices = talents.Single(
                talent => talent.Value == "Hybrid Skill Choices");
            Assert.IsNull(hybridSkillChoices.ActiveSkillGrant);
            CollectionAssert.AreEqual(
                new[] { "Sorcery" },
                hybridSkillChoices.SkillGroupGrant!.RequestedGroupNames.ToArray());

            CharacterCreationTalentSkillGroupGrantProjection hybridActiveQuantity = talents.Single(
                talent => talent.Value == "Hybrid Active Quantity").SkillGroupGrant!;
            Assert.AreEqual(1, hybridActiveQuantity.Quantity,
                "skillqty takes precedence over skillgroupqty in the one effective lane.");

            CharacterCreationTalentActiveSkillGrantProjection hybridInvalidActiveValue =
                talents.Single(talent => talent.Value == "Hybrid Invalid Active Value")
                    .ActiveSkillGrant!;
            Assert.AreEqual(5, hybridInvalidActiveValue.BaseRating);
            Assert.AreEqual(CharacterCreationTalentGrantImprovementKinds.SkillGroupBase,
                hybridInvalidActiveValue.ImprovementKind,
                "An unparsable skillval falls back to skillgroupval for persisted authority.");

            CharacterCreationTalentActiveSkillGrantProjection whitespaceNegative = talents.Single(
                talent => talent.Value == "Whitespace Negative Numeric").ActiveSkillGrant!;
            Assert.AreEqual(1, whitespaceNegative.Quantity);
            Assert.AreEqual(-2, whitespaceNegative.BaseRating,
                "Legacy int.TryParse accepts numeric whitespace and preserves negative ratings.");

            CharacterCreationTalentActiveSkillGrantProjection resonance = talents.Single(talent =>
                talent.Value == "Resonance").ActiveSkillGrant!;
            Assert.IsTrue(resonance.IsSupported, string.Join(",", resonance.Blockers));
            CollectionAssert.AreEquivalent(
                new[] { "Cybercombat", "Computer", "Compiling" },
                resonance.Options.Select(option => option.CanonicalName).ToArray());

            CharacterCreationTalentActiveSkillGrantProjection matrix = talents.Single(talent =>
                talent.Value == "Matrix").ActiveSkillGrant!;
            Assert.IsTrue(matrix.IsSupported, string.Join(",", matrix.Blockers));
            Assert.IsTrue(matrix.Options.All(option => option.SkillGroup is
                "Cracking" or "Electronics"));

            CharacterCreationTalentActiveSkillGrantProjection specific = talents.Single(talent =>
                talent.Value == "Specific").ActiveSkillGrant!;
            Assert.IsTrue(specific.IsSupported, string.Join(",", specific.Blockers));
            CollectionAssert.AreEqual(
                new[] { "Arcana", "Assensing" },
                specific.Options.Select(option => option.CanonicalName).ToArray());

            CharacterCreationTalentActiveSkillGrantProjection emptySpecific = talents.Single(talent =>
                talent.Value == "Empty Specific").ActiveSkillGrant!;
            Assert.IsTrue(emptySpecific.IsSupported, string.Join(",", emptySpecific.Blockers));
            Assert.IsEmpty(emptySpecific.SpecificSkillChoiceNames);
            CollectionAssert.AreEqual(
                emptySpecific.Options.OrderBy(
                        option => option.CanonicalName,
                        StringComparer.Ordinal)
                    .ThenBy(option => option.SourceId, StringComparer.Ordinal)
                    .Select(option => option.SourceId)
                    .ToArray(),
                emptySpecific.Options.Select(option => option.SourceId).ToArray());
            Assert.AreEqual(7, emptySpecific.Options.Count);

            CharacterCreationTalentActiveSkillGrantProjection xpath = talents.Single(talent =>
                talent.Value == "XPath").ActiveSkillGrant!;
            Assert.IsTrue(xpath.IsSupported, string.Join(",", xpath.Blockers));
            Assert.AreEqual(pinnedXPath, xpath.SkillTypeQuery);
            Assert.IsFalse(xpath.Options.Any(option => option.CanonicalName is
                "Spellcasting" or "Compiling"));

            CharacterCreationTalentActiveSkillGrantProjection unknownXPath = talents.Single(talent =>
                talent.Value == "Unknown XPath").ActiveSkillGrant!;
            Assert.IsFalse(unknownXPath.IsSupported);
            Assert.IsEmpty(unknownXPath.Options);
            CollectionAssert.Contains(
                unknownXPath.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.TalentSkillGrantAuthorityUnsupported);
            foreach ((string value, string rawQuery) in new[]
                     {
                         ("Empty XPath", string.Empty),
                         ("Whitespace XPath", " "),
                         ("Outer XPath", " category = 'Combat Active' ")
                     })
            {
                CharacterCreationTalentActiveSkillGrantProjection invalidXPath = talents.Single(
                    talent => talent.Value == value).ActiveSkillGrant!;
                Assert.IsFalse(invalidXPath.IsSupported);
                Assert.IsEmpty(invalidXPath.Options);
                Assert.AreEqual(rawQuery, invalidXPath.RawSelectorTypeQuery);
                Assert.AreEqual(rawQuery, invalidXPath.SkillTypeQuery);
            }

            CharacterCreationTalentActiveSkillGrantProjection defaultGrant = talents.Single(talent =>
                talent.Value == "Default").ActiveSkillGrant!;
            Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.Default, defaultGrant.SkillType);
            Assert.IsTrue(defaultGrant.IsSupported, string.Join(",", defaultGrant.Blockers));

            CharacterCreationTalentActiveSkillGrantProjection missingType = talents.Single(talent =>
                talent.Value == "Missing Type").ActiveSkillGrant!;
            Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.Default, missingType.SkillType);
            Assert.IsTrue(missingType.IsSupported, string.Join(",", missingType.Blockers));
            Assert.IsEmpty(missingType.SpecificSkillChoiceNames);
            Assert.AreEqual(emptySpecific.Options.Count, missingType.Options.Count);

            CharacterCreationTalentActiveSkillGrantProjection clampedActive = talents.Single(talent =>
                talent.Value == "Clamped Active").ActiveSkillGrant!;
            Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.MaximumPromptSlots,
                clampedActive.Quantity);
            Assert.IsTrue(clampedActive.IsSupported, string.Join(",", clampedActive.Blockers));

            CharacterCreationTalentActiveSkillGrantProjection unknownActive = talents.Single(talent =>
                talent.Value == "Unknown Active").ActiveSkillGrant!;
            Assert.IsTrue(unknownActive.IsSupported, string.Join(",", unknownActive.Blockers));
            Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.Default,
                unknownActive.SkillType);
            Assert.AreEqual("unknown", unknownActive.RawSelectorType);
            Assert.AreEqual(CharacterCreationTalentGrantSelectorTypeSources.SkillType,
                unknownActive.SelectorTypeSource);
            Assert.AreEqual(emptySpecific.Options.Count, unknownActive.Options.Count);
            CharacterCreationTalentActiveSkillGrantProjection unknownAttrDefault = talents.Single(
                talent => talent.Value == "Unknown Attr Default").ActiveSkillGrant!;
            Assert.IsTrue(unknownAttrDefault.IsSupported,
                string.Join(",", unknownAttrDefault.Blockers));
            Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.Default,
                unknownAttrDefault.SkillType);
            Assert.AreEqual(string.Empty, unknownAttrDefault.SkillTypeQuery,
                "A non-XPATH selector ignores its xpath attribute in legacy dispatch.");
            Assert.AreEqual("category = 'Combat Active'",
                unknownAttrDefault.RawSelectorTypeQuery);
            foreach ((string value, string rawQuery) in new[]
                     {
                         ("Empty Attr Default", string.Empty),
                         ("Whitespace Attr Default", " "),
                         ("Outer Attr Default", " category = 'Combat Active' ")
                     })
            {
                CharacterCreationTalentActiveSkillGrantProjection ignoredQuery = talents.Single(
                    talent => talent.Value == value).ActiveSkillGrant!;
                Assert.IsTrue(ignoredQuery.IsSupported,
                    $"{value}: {string.Join(",", ignoredQuery.Blockers)}");
                Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.Default,
                    ignoredQuery.SkillType);
                Assert.AreEqual(rawQuery, ignoredQuery.RawSelectorTypeQuery);
                Assert.AreEqual(string.Empty, ignoredQuery.SkillTypeQuery);
            }

            CharacterCreationPriorityTalentOptionProjection primaryChoices = talents.Single(
                talent => talent.Value == "Primary Choices");
            Assert.IsNull(primaryChoices.SkillGroupGrant,
                "The repaired choices alias is limited to skillgrouptype provenance.");
            Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.Default,
                primaryChoices.ActiveSkillGrant!.SkillType);
            Assert.IsTrue(primaryChoices.ActiveSkillGrant.IsSupported,
                string.Join(",", primaryChoices.ActiveSkillGrant.Blockers));
            foreach (string value in new[] { "Empty Type", "Whitespace Type" })
            {
                CharacterCreationTalentActiveSkillGrantProjection legacyDefault = talents.Single(
                    talent => talent.Value == value).ActiveSkillGrant!;
                Assert.IsTrue(legacyDefault.IsSupported,
                    $"{value}: {string.Join(",", legacyDefault.Blockers)}");
                Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.Default,
                    legacyDefault.SkillType);
                Assert.AreEqual(CharacterCreationTalentGrantSelectorTypeSources.SkillType,
                    legacyDefault.SelectorTypeSource);
                Assert.AreEqual(value == "Whitespace Type" ? " " : string.Empty,
                    legacyDefault.RawSelectorType);
            }
            foreach (string value in new[]
                     {
                         "Zero Active", "Negative Active", "Empty Active",
                         "Unparseable Active"
                     })
            {
                CharacterCreationPriorityTalentOptionProjection noPrompt = talents.Single(talent =>
                    talent.Value == value);
                Assert.IsNull(noPrompt.ActiveSkillGrant);
                Assert.IsNull(noPrompt.SkillGroupGrant,
                    "An active branch with no prompts still takes precedence over group fields.");
            }

            CharacterCreationTalentSkillGroupGrantProjection legacy = talents.Single(talent =>
                talent.Value == "Legacy Choices").SkillGroupGrant!;
            Assert.IsTrue(legacy.IsSupported, string.Join(",", legacy.Blockers));
            Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.Choices, legacy.SkillGroupType);
            Assert.AreEqual(
                CharacterCreationTalentSkillGrantTypes.GroupChoiceAliasCompatibility,
                legacy.CompatibilityMarker);
            CollectionAssert.Contains(
                legacy.SourceAnchorIds.ToList(),
                $"compatibility:{legacy.CompatibilityMarker}");

            CharacterCreationTalentSkillGroupGrantProjection grouped = talents.Single(talent =>
                talent.Value == "Grouped").SkillGroupGrant!;
            Assert.IsTrue(grouped.IsSupported, string.Join(",", grouped.Blockers));
            Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.Grouped, grouped.SkillGroupType);
            Assert.AreEqual(string.Empty, grouped.CompatibilityMarker);
            CollectionAssert.Contains(
                grouped.Options.Single().MemberSkillSourceIds.ToList(),
                "11111111-1111-1111-1111-111111111111");

            CharacterCreationTalentSkillGroupGrantProjection emptyGrouped = talents.Single(talent =>
                talent.Value == "Empty Grouped").SkillGroupGrant!;
            Assert.IsTrue(emptyGrouped.IsSupported, string.Join(",", emptyGrouped.Blockers));
            Assert.IsEmpty(emptyGrouped.RequestedGroupNames);
            CollectionAssert.AreEqual(
                new[] { "Cracking", "Electronics", "Sorcery" },
                emptyGrouped.Options.Select(option => option.CanonicalName).ToArray());

            CharacterCreationTalentSkillGroupGrantProjection clampedGrouped = talents.Single(talent =>
                talent.Value == "Clamped Grouped").SkillGroupGrant!;
            Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.MaximumPromptSlots,
                clampedGrouped.Quantity);
            Assert.IsTrue(clampedGrouped.IsSupported, string.Join(",", clampedGrouped.Blockers));
            foreach (string value in new[]
                     {
                         "Zero Group", "Negative Group", "Unparseable Group"
                     })
            {
                Assert.IsNull(talents.Single(talent => talent.Value == value).SkillGroupGrant);
            }
            CharacterCreationPriorityTalentOptionProjection unknownGroup = talents.Single(talent =>
                talent.Value == "Unknown Group");
            Assert.IsNull(unknownGroup.SkillGroupGrant);
            Assert.IsTrue(unknownGroup.ActiveSkillGrant!.IsSupported,
                string.Join(",", unknownGroup.ActiveSkillGrant.Blockers));
            Assert.AreEqual(CharacterCreationTalentSkillGrantTypes.Default,
                unknownGroup.ActiveSkillGrant.SkillType);
            Assert.AreEqual(CharacterCreationTalentGrantImprovementKinds.SkillGroupBase,
                unknownGroup.ActiveSkillGrant.ImprovementKind);
            Assert.AreEqual(CharacterCreationTalentGrantSelectorTypeSources.SkillGroupType,
                unknownGroup.ActiveSkillGrant.SelectorTypeSource);
            Assert.AreEqual("unknown", unknownGroup.ActiveSkillGrant.RawSelectorType);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Talent_skill_authority_fails_closed_on_distinct_ordinary_skill_name_collision()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(
                root,
                "<talents>" + TalentGrant(
                    "Active",
                    "<skillqty>1</skillqty><skillval>2</skillval><skilltype>active</skilltype>")
                + "</talents>");
            File.WriteAllText(
                Path.Combine(root, "data", "skills.xml"),
                "<chummer><skillgroups/><skills>"
                + Skill("11111111-1111-1111-1111-111111111111", "Duplicate", "LOG",
                    "Technical Active", null, "SR5")
                + Skill("22222222-2222-2222-2222-222222222222", "Duplicate", "INT",
                    "Technical Active", null, "SR5")
                + "</skills></chummer>");

            ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority authority));
            Assert.IsFalse(authority.IsAuthoritative);
            CollectionAssert.Contains(
                authority.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.TalentSkillGrantAuthorityUnsupported);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Priority_authority_projects_nonzero_heritage_karma_from_effective_source()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            string prioritiesPath = Path.Combine(root, "data", "priorities.xml");
            File.WriteAllText(
                prioritiesPath,
                File.ReadAllText(prioritiesPath).Replace(
                    "<karma>0</karma>",
                    "<karma>7</karma>",
                    StringComparison.Ordinal));

            ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority authority));
            Assert.IsTrue(authority.IsAuthoritative, string.Join(",", authority.Blockers));
            CharacterCreationPriorityHeritageOptionProjection human = authority.Options.Single(option =>
                    option.CategoryId == CharacterCreationPriorityCategoryIds.Heritage
                    && option.Rank == "A")
                .HeritageOptions.Single(option => option.MetatypeName == "Human");
            Assert.AreEqual(7, human.KarmaCost);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Priority_authority_rejects_metatype_custom_data_and_detects_its_digest_drift()
    {
        string root = CreateTempDirectory();
        try
        {
            const string directoryName = "Unsafe Metatypes";
            const string customSetting =
                "<customdatadirectoryname><directoryname>Unsafe Metatypes</directoryname>"
                + "<order>0</order><enabled>True</enabled></customdatadirectoryname>";
            WriteBaseContent(
                root,
                customSetting,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray>ABCDE</priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            WritePriorityFixture(root);
            string customRoot = Path.Combine(root, "customdata", directoryName);
            Directory.CreateDirectory(customRoot);
            string amendmentPath = Path.Combine(customRoot, "amend_metatypes.xml");
            File.WriteAllText(
                amendmentPath,
                "<chummer><metatypes><metatype><name>Human</name>"
                + "<karma amendoperation=\"replace\">1</karma></metatype></metatypes></chummer>");
            ICharacterSourceDataContext context = CreateContext(
                root,
                CharacterXml(
                    "<customdatadirectorynames><directoryname>Unsafe Metatypes</directoryname>"
                    + "</customdatadirectorynames>"))!;

            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority unsupported));
            Assert.IsFalse(unsupported.IsAuthoritative);
            Assert.IsTrue(CharacterCreationPrerequisiteAuthorityDigest.IsCanonical(
                unsupported.SelectedCustomDataInputsDigest));
            CollectionAssert.Contains(
                unsupported.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.MetatypeCustomDataUnsupported);

            File.AppendAllText(amendmentPath, "\n");
            Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority drifted));
            Assert.IsFalse(drifted.IsAuthoritative);
            CollectionAssert.Contains(
                drifted.Blockers.ToList(),
                CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Priority_projection_fails_closed_on_ambiguous_rows_missing_attributes_and_namespaces()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>25</buildpoints>"
                + "<priorityarray></priorityarray><prioritytable>Standard</prioritytable>"
                + "<sumtoten>10</sumtoten>");
            string path = Path.Combine(root, "data", "priorities.xml");

            WritePriorityFixture(root);
            ICharacterSourceDataContext defaultArray = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(defaultArray.TryResolveCreationPrerequisiteAuthority(
                out CharacterCreationPrerequisiteAuthority defaultArrayAuthority));
            Assert.IsTrue(defaultArrayAuthority.IsAuthoritative,
                string.Join(",", defaultArrayAuthority.Blockers));
            CollectionAssert.AreEqual(
                new[] { "A", "B", "C", "D", "E" },
                defaultArrayAuthority.PriorityArray.ToArray());
            string canonical = File.ReadAllText(path);
            File.WriteAllText(
                path,
                canonical.Replace(
                    "</priorities>",
                    "<priority><id>10000000-0000-0000-0000-000000000001</id>"
                    + "<name>duplicate</name><value>A</value><category>Heritage</category>"
                    + "</priority></priorities>",
                    StringComparison.Ordinal));
            AssertPriorityBlocker(root, CharacterCreationPrerequisiteBlockers.PriorityRowsInvalid);

            WritePriorityFixture(root);
            File.WriteAllText(
                path,
                File.ReadAllText(path).Replace(
                    "<attributes>24</attributes>",
                    string.Empty,
                    StringComparison.Ordinal));
            AssertPriorityBlocker(root, CharacterCreationPrerequisiteBlockers.PriorityRowsInvalid);

            WritePriorityFixture(root);
            File.WriteAllText(
                path,
                File.ReadAllText(path).Replace(
                    "<chummer>",
                    "<chummer xmlns=\"urn:unsupported\">",
                    StringComparison.Ordinal));
            AssertPriorityBlocker(
                root,
                CharacterCreationPrerequisiteBlockers.PriorityCategoriesInvalid);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Canonical_life_module_profile_exposes_exact_750_karma_authority()
    {
        string coreRoot = FindCoreRoot();
        ICharacterSourceDataContext context = CreateContext(
            coreRoot,
            $"<character><settings>{CanonicalLifeModuleSettingsId}</settings></character>")!;

        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryResolveCreationSourceProfile(
            out CharacterCreationSourceProfileAuthority authority));
        Assert.AreEqual(CharacterCreationBuildMethods.LifeModules, authority.BuildMethod);
        Assert.AreEqual(750, authority.BuildPoints);
        Assert.IsTrue(authority.LifeModuleBudgetIsExact);
        Assert.IsEmpty(authority.BudgetBlockers);
        CollectionAssert.Contains(authority.EnabledSourcebooks.ToList(), "RF");
        CollectionAssert.Contains(authority.EnabledSourcebooks.ToList(), "SR5");
    }

    [TestMethod]
    public void Creation_budget_profile_rejects_missing_duplicate_mismatched_and_negative_fields()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty, "");
            CharacterCreationSourceProfileAuthority missing = ResolveCreationProfile(root);
            Assert.IsFalse(missing.LifeModuleBudgetIsExact);
            CollectionAssert.Contains(
                missing.BudgetBlockers.ToList(),
                CharacterCreationFoundationBlockers.LifeModuleBudgetProfileBuildMethodInvalid);
            CollectionAssert.Contains(
                missing.BudgetBlockers.ToList(),
                CharacterCreationFoundationBlockers.LifeModuleBudgetProfileBuildPointsInvalid);

            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>LifeModule</buildmethod><buildmethod>LifeModule</buildmethod>"
                + "<buildpoints>750</buildpoints><buildpoints>750</buildpoints>");
            CharacterCreationSourceProfileAuthority duplicate = ResolveCreationProfile(root);
            Assert.IsFalse(duplicate.LifeModuleBudgetIsExact);
            CollectionAssert.Contains(
                duplicate.BudgetBlockers.ToList(),
                CharacterCreationFoundationBlockers.LifeModuleBudgetProfileBuildMethodInvalid);
            CollectionAssert.Contains(
                duplicate.BudgetBlockers.ToList(),
                CharacterCreationFoundationBlockers.LifeModuleBudgetProfileBuildPointsInvalid);

            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>Priority</buildmethod><buildpoints>750</buildpoints>");
            CharacterCreationSourceProfileAuthority mismatch = ResolveCreationProfile(root);
            Assert.IsFalse(mismatch.LifeModuleBudgetIsExact);
            CollectionAssert.Contains(
                mismatch.BudgetBlockers.ToList(),
                CharacterCreationFoundationBlockers.LifeModuleBudgetProfileBuildMethodMismatch);

            WriteBaseContent(
                root,
                string.Empty,
                "<buildmethod>LifeModule</buildmethod><buildpoints>-1</buildpoints>");
            CharacterCreationSourceProfileAuthority negative = ResolveCreationProfile(root);
            Assert.IsFalse(negative.LifeModuleBudgetIsExact);
            CollectionAssert.Contains(
                negative.BudgetBlockers.ToList(),
                CharacterCreationFoundationBlockers.LifeModuleBudgetProfileBuildPointsInvalid);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Creation_source_profile_comes_from_saved_settings_and_binds_raw_profile_inputs()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, customDataSetting: string.Empty);
            ICharacterSourceDataContext first = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(first.TryResolveCreationSourceProfile(
                out CharacterCreationSourceProfileAuthority firstAuthority));
            CollectionAssert.AreEqual(
                new[] { "SG", "SR5" },
                firstAuthority.EnabledSourcebooks.ToArray());

            string settingsPath = Path.Combine(root, "data", "settings.xml");
            File.AppendAllText(settingsPath, "\n");
            ICharacterSourceDataContext second = CreateContext(root, CharacterXml())!;
            Assert.IsTrue(second.TryResolveCreationSourceProfile(
                out CharacterCreationSourceProfileAuthority secondAuthority));

            Assert.AreEqual(SettingsId, firstAuthority.SettingsProfileId);
            Assert.AreNotEqual(
                firstAuthority.RawProfileInputsDigest,
                secondAuthority.RawProfileInputsDigest,
                "Changing raw settings.xml bytes must change the profile authority digest.");
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Context_resolves_base_grade_and_vehicle_mod_source_values()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, customDataSetting: string.Empty);
            ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;

            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryIsBookEnabled("sg", out bool streetGrimoireEnabled));
            Assert.IsTrue(streetGrimoireEnabled);
            Assert.IsTrue(context.TryIsBookEnabled("FA", out bool forbiddenArcanaEnabled));
            Assert.IsFalse(forbiddenArcanaEnabled);
            Assert.IsFalse(context.TryIsBookEnabled(string.Empty, out _));
            Assert.IsTrue(context.TryResolveCyberwareGradeDeviceRating("Standard", "Cyberware", out int rating));
            Assert.AreEqual(4, rating);
            Assert.IsTrue(context.TryResolveCyberwareGradeDeviceRating("Alphaware", "Cyberware", out int fallbackRating));
            Assert.AreEqual(3, fallbackRating);
            Assert.IsTrue(context.TryResolveMaxNuyenDecimals(out int maximumNuyenDecimals));
            Assert.AreEqual(3, maximumNuyenDecimals);
            Assert.IsTrue(context.TryResolveGroupMembershipKarmaCosts(out int joinCost, out int leaveCost));
            Assert.AreEqual(5, joinCost);
            Assert.AreEqual(1, leaveCost);
            Assert.IsTrue(context.TryResolveKarmaNuyenExchangeRates(
                out decimal workingForPeopleRate,
                out decimal workingForManRate));
            Assert.AreEqual(1_500m, workingForPeopleRate);
            Assert.AreEqual(2_000m, workingForManRate);

            Assert.IsTrue(context.TryResolveVehicleModBonuses(
                VehicleModId,
                "Gyro-Stabilization",
                out CharacterVehicleModSourceBonuses bonuses));
            Assert.AreEqual("Rating + 1", bonuses.BodyExpression);
            Assert.AreEqual("2", bonuses.DeviceRatingExpression);
            Assert.AreEqual("3", bonuses.MatrixConditionExpression);
            Assert.AreEqual("1", bonuses.WirelessBodyExpression);
            Assert.AreEqual("4", bonuses.WirelessDeviceRatingExpression);
            Assert.AreEqual("5", bonuses.WirelessMatrixConditionExpression);

            Assert.IsTrue(context.TryResolveVehicleModBonuses(
                Guid.NewGuid().ToString("D"),
                "Removed Source Item",
                out CharacterVehicleModSourceBonuses missing));
            Assert.AreEqual(CharacterVehicleModSourceBonuses.Empty, missing);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Context_applies_highest_priority_governed_overlay()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, customDataSetting: string.Empty);
            string amendsRoot = Path.Combine(root, "amends");
            WriteOverlay(amendsRoot, "low", priority: 10, deviceRating: 6);
            WriteOverlay(amendsRoot, "high", priority: 20, deviceRating: 8);

            ICharacterSourceDataContext context = CreateContext(root, CharacterXml(), amendsRoot)!;

            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCyberwareGradeDeviceRating("Standard", "Cyberware", out int rating));
            Assert.AreEqual(8, rating);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Context_applies_selected_legacy_custom_data_in_profile_order()
    {
        string root = CreateTempDirectory();
        try
        {
            const string customId = "4b3a4c48-d2af-4e46-9d27-9f06eab83c0c";
            WriteBaseContent(
                root,
                $"<customdatadirectoryname><directoryname>{customId}&gt;1.0</directoryname><order>0</order><enabled>True</enabled></customdatadirectoryname>");
            string customRoot = Path.Combine(root, "customdata", "My Rules");
            Directory.CreateDirectory(customRoot);
            File.WriteAllText(
                Path.Combine(customRoot, "manifest.xml"),
                $"<manifest><guid>{customId}</guid><version>2.0.0</version></manifest>");
            File.WriteAllText(
                Path.Combine(customRoot, "amend_cyberware.xml"),
                "<chummer><grades><grade><name>Standard</name><devicerating>7</devicerating></grade></grades></chummer>");
            File.WriteAllText(
                Path.Combine(customRoot, "amend_vehicles.xml"),
                $"<chummer><mods><mod><id>{VehicleModId}</id><bonus><body>Rating + 2</body><devicerating>6</devicerating><matrixcmbonus>7</matrixcmbonus></bonus></mod></mods></chummer>");

            ICharacterSourceDataContext context = CreateContext(
                root,
                CharacterXml("<customdatadirectorynames><directoryname>My Rules</directoryname></customdatadirectorynames>"))!;

            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCyberwareGradeDeviceRating("Standard", "Cyberware", out int rating));
            Assert.AreEqual(7, rating);
            Assert.IsTrue(context.TryResolveVehicleModBonuses(
                VehicleModId,
                "Gyro-Stabilization",
                out CharacterVehicleModSourceBonuses bonuses));
            Assert.AreEqual("Rating + 2", bonuses.BodyExpression);
            Assert.AreEqual("6", bonuses.DeviceRatingExpression);
            Assert.AreEqual("7", bonuses.MatrixConditionExpression);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Context_applies_same_phase_custom_files_in_alphabetical_order()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                "<customdatadirectoryname><directoryname>Ordered Rules</directoryname><order>0</order><enabled>True</enabled></customdatadirectoryname>");
            string customRoot = Path.Combine(root, "customdata", "Ordered Rules");
            Directory.CreateDirectory(customRoot);
            File.WriteAllText(
                Path.Combine(customRoot, "amend_z_cyberware.xml"),
                "<chummer><grades><grade><name>Standard</name><devicerating>9</devicerating></grade></grades></chummer>");
            File.WriteAllText(
                Path.Combine(customRoot, "amend_a_cyberware.xml"),
                "<chummer><grades><grade><name>Standard</name><devicerating>6</devicerating></grade></grades></chummer>");

            ICharacterSourceDataContext context = CreateContext(
                root,
                CharacterXml("<customdatadirectorynames><directoryname>Ordered Rules</directoryname></customdatadirectorynames>"))!;

            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCyberwareGradeDeviceRating("Standard", "Cyberware", out int rating));
            Assert.AreEqual(9, rating);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Spirit_catalog_applies_selected_custom_additions_and_amendments_exactly()
    {
        string root = CreateTempDirectory();
        try
        {
            const string customId = "5b3a4c48-d2af-4e46-9d27-9f06eab83c0c";
            const string fireId = "a1111111-1111-1111-1111-111111111111";
            const string airId = "a2222222-2222-2222-2222-222222222222";
            const string waterId = "a3333333-3333-3333-3333-333333333333";
            WriteBaseContent(
                root,
                $"<customdatadirectoryname><directoryname>{customId}&gt;1.0</directoryname><order>0</order><enabled>True</enabled></customdatadirectoryname>");
            File.WriteAllText(
                Path.Combine(root, "data", "traditions.xml"),
                $"<chummer><spirits><spirit><id>{fireId}</id><name>Spirit of Fire</name></spirit><spirit><id>{airId}</id><name>Spirit of Air</name></spirit></spirits></chummer>");

            string customRoot = Path.Combine(root, "customdata", "Spirit Rules");
            Directory.CreateDirectory(customRoot);
            File.WriteAllText(
                Path.Combine(customRoot, "manifest.xml"),
                $"<manifest><guid>{customId}</guid><version>2.0.0</version></manifest>");
            File.WriteAllText(
                Path.Combine(customRoot, "custom_traditions.xml"),
                $"<chummer><spirits><spirit><id>{waterId}</id><name>Spirit of Water</name></spirit></spirits></chummer>");
            File.WriteAllText(
                Path.Combine(customRoot, "amend_traditions.xml"),
                $"<chummer><spirits><spirit><id>{airId}</id><name amendoperation=\"REPLACE\">Spirit of Storm</name></spirit></spirits></chummer>");

            ICharacterSourceDataContext context = CreateContext(
                root,
                CharacterXml("<customdatadirectorynames><directoryname>Spirit Rules</directoryname></customdatadirectorynames>"))!;

            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveSpiritCatalogNames("Spirit", out IReadOnlyList<string> names));
            CollectionAssert.AreEqual(
                new[] { "Spirit of Fire", "Spirit of Storm", "Spirit of Water" },
                names.ToArray());
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Context_rejects_saved_custom_directory_mismatch_and_unknown_settings()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, customDataSetting: string.Empty);

            Assert.IsNull(CreateContext(
                root,
                CharacterXml("<customdatadirectorynames><directoryname>Unexpected Rules</directoryname></customdatadirectorynames>")));
            Assert.IsNull(CreateContext(
                root,
                $"<character><settings>{Guid.NewGuid():D}</settings></character>"));
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Targeted_unsupported_amend_operation_fails_closed()
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(
                root,
                "<customdatadirectoryname><directoryname>Unsafe Rules</directoryname><order>0</order><enabled>True</enabled></customdatadirectoryname>");
            string customRoot = Path.Combine(root, "customdata", "Unsafe Rules");
            Directory.CreateDirectory(customRoot);
            File.WriteAllText(
                Path.Combine(customRoot, "amend_cyberware.xml"),
                "<chummer><grades><grade amendoperation=\"multiply\"><name>Standard</name><devicerating>9</devicerating></grade></grades></chummer>");
            ICharacterSourceDataContext context = CreateContext(
                root,
                CharacterXml("<customdatadirectorynames><directoryname>Unsafe Rules</directoryname></customdatadirectorynames>"))!;

            Assert.IsNotNull(context);
            Assert.IsFalse(context.TryResolveCyberwareGradeDeviceRating("Standard", "Cyberware", out _));
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [TestMethod]
    public void Foundation_effect_sources_bind_saved_profile_books_and_real_catalogs()
    {
        const string profileId = "8a31af6d-7137-4284-872b-7d8087e156c6";
        ICharacterSourceDataContext context = CreateContext(FindCoreRoot(),
            $"<character><settings>{profileId}</settings><buildmethod>LifeModule</buildmethod>"
            + "<created>False</created><ruleset>sr5</ruleset></character>")!;
        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryResolveCreationFoundationEffectSources(out var sources));
        Assert.IsNotNull(sources);
        Assert.AreEqual(profileId, sources.SettingsProfileId);
        Assert.IsTrue(context.TryResolveCreationSourceProfile(out var profile));
        Assert.AreEqual(profile.RawProfileInputsDigest, sources.ProfileInputsDigest);
        Assert.IsTrue(sources.TryCreateAuthorities(out var skills, out var qualities, out var levels, out string digest));
        Assert.IsTrue(levels!.TryResolveExact("SINner", 1, qualities!, out var national));
        Assert.AreEqual("SINner (National)", national!.CanonicalName);
        Assert.IsTrue(skills!.TryResolveExactActive("Perception", out var perception));
        Assert.IsTrue(skills.TryResolveExactGroup("Close Combat", out _));
        Assert.IsTrue(qualities!.TryResolveExact("Uncouth", out var uncouth));
        Assert.IsTrue(qualities.TryGetDefinition(uncouth!, out _, out _));
        Assert.IsNotNull(perception);
        Assert.IsTrue(CharacterCreationFoundationDraftLedgerIntegrity.IsCanonicalDigest(digest));

        // Keep the complete catalogs for ambiguity checks, but never resolve a
        // disabled book or accept a previously bound target through that filter.
        var disabled = sources with { EnabledSourcebooks = new[] { "RF" } };
        Assert.IsTrue(disabled.TryCreateAuthorities(out skills, out qualities, out levels, out string disabledDigest));
        Assert.IsFalse(levels!.TryResolveExact("SINner", 1, qualities!, out _));
        Assert.IsFalse(skills!.TryResolveExactActive("Perception", out _));
        Assert.IsFalse(skills.TryResolveExactGroup("Close Combat", out _));
        Assert.IsFalse(qualities!.TryResolveExact("Uncouth", out _));
        Assert.IsFalse(qualities.TryGetDefinition(uncouth!, out _, out _));
        Assert.AreNotEqual(digest, disabledDigest);
    }

    [TestMethod]
    [DataRow("<created>True</created><buildmethod>LifeModule</buildmethod>")]
    [DataRow("<created>False</created><buildmethod>Karma</buildmethod>")]
    [DataRow("<created>False</created><buildmethod>LifeModule</buildmethod><ruleset>sr6</ruleset>")]
    [DataRow("<created>False</created>")]
    public void Foundation_effect_sources_reject_nonmatching_character_scope(string characterFields)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteQualityCatalog(root, QualityRow("<source>SR5</source>"));
            CopyCanonicalDataFiles(root, "qualitylevels.xml");
            var context = CreateContext(root, CharacterXml(characterFields));
            Assert.IsNotNull(context);
            Assert.IsFalse(context.TryResolveCreationFoundationEffectSources(out var sources));
            Assert.IsNull(sources);
        }
        finally { DeleteTempDirectory(root); }
    }

    [TestMethod]
    [DataRow("settings.xml")]
    [DataRow("skills.xml")]
    [DataRow("qualities.xml")]
    [DataRow("qualitylevels.xml")]
    public void Foundation_effect_sources_reject_source_drift_after_capture(string fileName)
    {
        string root = CreateTempDirectory();
        try
        {
            WriteBaseContent(root, string.Empty);
            WriteQualityCatalog(root, QualityRow("<source>SR5</source>"));
            CopyCanonicalDataFiles(root, "qualitylevels.xml");
            var context = CreateContext(root, CharacterXml(
                "<created>False</created><buildmethod>LifeModule</buildmethod>"));
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveCreationFoundationEffectSources(out var before));
            Assert.IsNotNull(before);
            string path = Path.Combine(root, "data", fileName);
            if (fileName == "settings.xml")
                File.WriteAllText(path, File.ReadAllText(path).Replace("<book>SR5</book>", "<book>RF</book>", StringComparison.Ordinal));
            else
                RewriteFirstElementValueSameLength(path, "name");
            Assert.IsFalse(context.TryResolveCreationFoundationEffectSources(out var after));
            Assert.IsNull(after);
        }
        finally { DeleteTempDirectory(root); }
    }

    private static ICharacterSourceDataContext? CreateContext(
        string root,
        string characterXml,
        string? amendsRoot = null)
    {
        var overlays = new FileSystemContentOverlayCatalogService(root, root, amendsRoot);
        var resolver = new FileSystemCharacterSourceDataResolver(overlays);
        return resolver.TryCreateContext(characterXml);
    }

    private static void CopyCanonicalDataFiles(string destinationRoot, params string[] fileNames)
    {
        string sourceData = Path.Combine(FindCoreRoot(), "Chummer", "data");
        string destinationData = Path.Combine(destinationRoot, "data");
        Directory.CreateDirectory(destinationData);
        foreach (string fileName in fileNames)
        {
            File.Copy(
                Path.Combine(sourceData, fileName),
                Path.Combine(destinationData, fileName));
        }
    }

    private static void RewriteFirstElementValueSameLength(string path, string elementName)
    {
        DateTime capturedWriteTime = File.GetLastWriteTimeUtc(path);
        string original = File.ReadAllText(path);
        string openingTag = $"<{elementName}>";
        int valueStart = original.IndexOf(openingTag, StringComparison.Ordinal);
        Assert.IsTrue(valueStart >= 0);
        valueStart += openingTag.Length;
        int valueEnd = original.IndexOf($"</{elementName}>", valueStart, StringComparison.Ordinal);
        Assert.IsTrue(valueEnd > valueStart);
        int characterIndex = Enumerable.Range(valueStart, valueEnd - valueStart)
            .First(index => char.IsAsciiLetter(original[index]));
        char replacement = original[characterIndex] == 'X' ? 'Y' : 'X';
        string tampered = original[..characterIndex] + replacement + original[(characterIndex + 1)..];
        Assert.AreEqual(original.Length, tampered.Length);
        File.WriteAllText(path, tampered);
        File.SetLastWriteTimeUtc(path, capturedWriteTime);
    }

    private sealed class MutableContentOverlayCatalogService(
        string baseDataPath,
        string baseLanguagePath,
        IReadOnlyList<ContentOverlayPack> overlays) : IContentOverlayCatalogService
    {
        public ContentOverlayCatalog GetCatalog() => new(baseDataPath, baseLanguagePath, overlays);

        public IReadOnlyList<string> GetDataDirectories() =>
            [baseDataPath, .. overlays.Where(pack => pack.Enabled).Select(pack => pack.DataPath)];

        public IReadOnlyList<string> GetLanguageDirectories() =>
            [baseLanguagePath, .. overlays.Where(pack => pack.Enabled).Select(pack => pack.LanguagePath)];

        public string ResolveDataFile(string fileName)
        {
            foreach (ContentOverlayPack pack in overlays
                         .Where(pack => pack.Enabled
                             && string.Equals(pack.Mode, ContentOverlayModes.ReplaceFile, StringComparison.Ordinal))
                         .OrderByDescending(pack => pack.Priority)
                         .ThenByDescending(pack => pack.Id, StringComparer.Ordinal))
            {
                string candidate = Path.Combine(pack.DataPath, fileName);
                if (File.Exists(candidate))
                    return candidate;
            }

            return Path.Combine(baseDataPath, fileName);
        }
    }

    private static string CharacterXml(string extra = "")
        => $"<character><settings>{SettingsId}</settings>{extra}</character>";

    private static string QualityRow(
        string citation,
        string id = QualityLevelId,
        string name = "Grounded Quality",
        string? idMarkup = null,
        string? nameMarkup = null)
        => $"<quality>{idMarkup ?? $"<id>{id}</id>"}{nameMarkup ?? $"<name>{name}</name>"}"
           + $"<category>Positive</category><limit>3</limit>{citation}</quality>";

    private static void WriteQualityCatalog(string root, string row)
        => File.WriteAllText(
            Path.Combine(root, "data", "qualities.xml"),
            $"<chummer><qualities>{row}</qualities></chummer>");

    private static CharacterCreationSourceProfileAuthority ResolveCreationProfile(string root)
    {
        ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;
        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryResolveCreationSourceProfile(
            out CharacterCreationSourceProfileAuthority authority));
        return authority;
    }

    private static void WriteBaseContent(
        string root,
        string customDataSetting,
        string? buildAuthorityXml = null)
    {
        buildAuthorityXml ??=
            "<buildmethod>LifeModule</buildmethod><buildpoints>750</buildpoints>";
        string data = Path.Combine(root, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(
            Path.Combine(data, "settings.xml"),
            $"<chummer><settings><setting><id>{SettingsId}</id><nuyenformat>#,0.###</nuyenformat><karmajoingroup>5</karmajoingroup><karmaleavegroup>1</karmaleavegroup><nuyenperbpwftp>1500</nuyenperbpwftp><nuyenperbpwftm>2000</nuyenperbpwftm><books><book>SR5</book><book>SG</book></books><customdatadirectorynames>{customDataSetting}</customdatadirectorynames>{buildAuthorityXml}<knowledgepointsexpression>({{INTUnaug}} + {{LOGUnaug}}) * 2</knowledgepointsexpression><usepointsonbrokengroups>False</usepointsonbrokengroups><breakskillgroupsincreatemode>False</breakskillgroupsincreatemode><specializationsbreakskillgroups>True</specializationsbreakskillgroups><alternatemetatypeattributekarma>False</alternatemetatypeattributekarma><reverseattributepriorityorder>False</reverseattributepriorityorder><karmacost><karmaattribute>5</karmaattribute></karmacost></setting></settings></chummer>");
        File.WriteAllText(
            Path.Combine(data, "metatypes.xml"),
            "<chummer><metatypes><metatype><id>a53d885d-a4a4-443d-b6a6-b0a55b0a96c7</id>"
            + "<name>Human</name><category>Metahuman</category><karma>0</karma>"
            + "<bodmin>1</bodmin><bodmax>6</bodmax><bodaug>10</bodaug>"
            + "<agimin>1</agimin><agimax>6</agimax><agiaug>10</agiaug>"
            + "<reamin>1</reamin><reamax>6</reamax><reaaug>10</reaaug>"
            + "<strmin>1</strmin><strmax>6</strmax><straug>10</straug>"
            + "<chamin>1</chamin><chamax>6</chamax><chaaug>10</chaaug>"
            + "<intmin>1</intmin><intmax>6</intmax><intaug>10</intaug>"
            + "<logmin>1</logmin><logmax>6</logmax><logaug>10</logaug>"
            + "<wilmin>1</wilmin><wilmax>6</wilmax><wilaug>10</wilaug>"
            + "<edgmin>2</edgmin><edgmax>7</edgmax><edgaug>7</edgaug>"
            + "<magmin>1</magmin><magmax>6</magmax><magaug>6</magaug>"
            + "<resmin>1</resmin><resmax>6</resmax><resaug>6</resaug>"
            + "<essmin>0</essmin><essmax>6</essmax><essaug>6</essaug>"
            + "<depmin>0</depmin><depmax>0</depmax><depaug>0</depaug>"
            + "<bonus/><source>SR5</source></metatype></metatypes></chummer>");
        File.WriteAllText(
            Path.Combine(data, "skills.xml"),
            "<chummer><skillgroups><name>Sorcery</name></skillgroups><skills><skill>"
            + "<id>40c72109-8924-45ca-a4d7-255b75e6a6b0</id><name>Spellcasting</name>"
            + "<category>Magical Active</category><skillgroup>Sorcery</skillgroup>"
            + "<source>SR5</source></skill></skills></chummer>");
        File.WriteAllText(
            Path.Combine(data, "cyberware.xml"),
            "<chummer><grades><grade><name>Standard</name><devicerating>4</devicerating></grade><grade><name>Alphaware</name></grade></grades></chummer>");
        File.WriteAllText(
            Path.Combine(data, "bioware.xml"),
            "<chummer><grades><grade><name>Standard</name><devicerating>2</devicerating></grade></grades></chummer>");
        File.WriteAllText(
            Path.Combine(data, "vehicles.xml"),
            $"<chummer><mods><mod><id>{VehicleModId}</id><name>Gyro-Stabilization</name><bonus><body>Rating + 1</body><devicerating>2</devicerating><matrixcmbonus>3</matrixcmbonus></bonus><wirelessbonus><body>1</body><devicerating>4</devicerating><matrixcmbonus>5</matrixcmbonus></wirelessbonus></mod></mods></chummer>");
    }

    private static void WriteSkillsAuthorityFixture(string root, string? firstActiveBody = null)
    {
        firstActiveBody ??=
            "<id>30000000-0000-0000-0000-000000000001</id><name>Running</name>"
            + "<attribute>AGI</attribute><category>Physical Active</category>"
            + "<default>True</default><skillgroup>Athletics</skillgroup><exotic>False</exotic>"
            + "<specs/><source>SR5</source>";
        File.WriteAllText(
            Path.Combine(root, "data", "skills.xml"),
            "<chummer><skills><skill>" + firstActiveBody + "</skill><skill>"
            + "<id>30000000-0000-0000-0000-000000000002</id><name>Gymnastics</name>"
            + "<attribute>AGI</attribute><category>Physical Active</category>"
            + "<default>True</default><skillgroup>Athletics</skillgroup><exotic>False</exotic>"
            + "<specs/><source>SR5</source>"
            + "</skill></skills><knowledgeskills><skill>"
            + "<id>40000000-0000-0000-0000-000000000001</id><name>English</name>"
            + "<attribute>INT</attribute><category>Language</category><default>False</default>"
            + "<skillgroup/><specs/><source>SR5</source>"
            + "</skill></knowledgeskills></chummer>");
    }

    private static void WriteOverlay(string amendsRoot, string id, int priority, int deviceRating)
    {
        string packRoot = Path.Combine(amendsRoot, id);
        string data = Path.Combine(packRoot, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(
            Path.Combine(packRoot, "manifest.json"),
            $"{{\"id\":\"{id}\",\"priority\":{priority},\"enabled\":true,\"mode\":\"merge-catalog\"}}");
        File.WriteAllText(
            Path.Combine(data, "cyberware.fragment.xml"),
            $"<chummer><grades><grade><name>Standard</name><devicerating>{deviceRating}</devicerating></grade></grades></chummer>");
    }

    private static string TalentGrant(string name, string grantXml) =>
        $"<talent><name>{name}</name><value>{name}</value>{grantXml}</talent>";

    private static string Skill(
        string id,
        string name,
        string attribute,
        string category,
        string? group,
        string source) =>
        $"<skill><id>{id}</id><name>{name}</name><attribute>{attribute}</attribute>"
        + $"<category>{category}</category>"
        + (group is null ? "<skillgroup/>" : $"<skillgroup>{group}</skillgroup>")
        + $"<source>{source}</source></skill>";

    private static void WritePriorityFixture(string root, string? talentXml = null)
    {
        talentXml ??=
            "<talents><talent><name>Mundane</name><value>Mundane</value>"
            + "<forbidden><oneof><metatype>A.I.</metatype></oneof></forbidden>"
            + "</talent></talents>";
        string[] categories = ["Heritage", "Talent", "Attributes", "Skills", "Resources"];
        string[] ranks = ["A", "B", "C", "D", "E"];
        Dictionary<string, int> attributePoints = new(StringComparer.Ordinal)
        {
            ["A"] = 24,
            ["B"] = 20,
            ["C"] = 16,
            ["D"] = 14,
            ["E"] = 12
        };
        Dictionary<string, (int Active, int Groups)> skillPoints = new(StringComparer.Ordinal)
        {
            ["A"] = (46, 10),
            ["B"] = (36, 5),
            ["C"] = (28, 2),
            ["D"] = (22, 0),
            ["E"] = (18, 0)
        };
        Dictionary<string, int> resourceNuyen = new(StringComparer.Ordinal)
        {
            ["A"] = 450000,
            ["B"] = 275000,
            ["C"] = 140000,
            ["D"] = 50000,
            ["E"] = 6000
        };
        int sequence = 1;
        string rows = string.Concat(categories.SelectMany(category => ranks.Select(rank =>
        {
            string attributes = category == "Attributes"
                ? $"<attributes>{attributePoints[rank]}</attributes>"
                : category == "Heritage"
                    ? "<metatypes><metatype><name>Human</name><value>1</value><karma>0</karma></metatype></metatypes>"
                    : category == "Talent"
                        ? talentXml
                        : category == "Skills"
                            ? $"<skills>{skillPoints[rank].Active}</skills>"
                              + $"<skillgroups>{skillPoints[rank].Groups}</skillgroups>"
                            : category == "Resources"
                                ? $"<resources>{resourceNuyen[rank]}</resources>"
                                : string.Empty;
            string id = $"00000000-0000-0000-0000-{sequence++:000000000000}";
            return $"<priority><id>{id}</id><name>{category}-{rank}</name><value>{rank}</value>"
                   + $"<category>{category}</category>{attributes}</priority>";
        })));
        File.WriteAllText(
            Path.Combine(root, "data", "priorities.xml"),
            "<chummer><categories><category>Heritage</category><category>Talent</category>"
            + "<category>Attributes</category><category>Skills</category><category>Resources</category>"
            + "</categories><priortysumtotenvalues><A>4</A><B>3</B><C>2</C><D>1</D><E>0</E>"
            + $"</priortysumtotenvalues><priorities>{rows}</priorities></chummer>");
    }

    private static void AssertPriorityBlocker(string root, string blocker)
    {
        ICharacterSourceDataContext context = CreateContext(root, CharacterXml())!;
        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(
            out CharacterCreationPrerequisiteAuthority authority));
        Assert.IsFalse(authority.IsAuthoritative);
        CollectionAssert.Contains(authority.Blockers.ToList(), blocker);
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"chummer-source-data-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static string FindCoreRoot()
    {
        DirectoryInfo? current = new(AppDomain.CurrentDomain.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Chummer", "data", "settings.xml")))
                return current.FullName;
            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate canonical Chummer/data/settings.xml.");
    }

    private static void DeleteTempDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
