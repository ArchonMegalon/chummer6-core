using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
    [TestMethod]
    public void Owned_gear_structural_xml_preserves_previous_canonical_bytes_without_mutating_input()
    {
        var structuralXml = typeof(CharacterCreationOwnedGearGraph1233).GetMethod("StructuralXml1277",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.IsNotNull(structuralXml);

        var inputs = new[]
        {
            "<root />",
            "<root></root>",
            "<root> \t\r\n </root>",
            "<root>player &amp; text é</root>",
            "<root xml:space=\"preserve\"></root>",
            "<root xml:space=\"preserve\"> \t </root>",
            "<root><!--keep--></root>",
            "<root> \t<!--keep-->\n</root>",
            "<root><![CDATA[]]></root>",
            "<root><![CDATA[ \t ]]></root>",
            "<root>\n <empty></empty>\n <leaf> \t </leaf>\n <text>player text</text>\n</root>",
            "<root>\n <!--keep-->\n <child />\n <?retained value?>\n</root>",
            "<root> before <child /> after <!--keep--><![CDATA[text]]></root>",
            "<root> before <child /> after <!--keep--></root>",
            "<root>\n <child /><![CDATA[ \t ]]>\n</root>",
            "<root>\n <child /><![CDATA[]]>\n</root>",
            "<root xml:space=\"preserve\">\n <inherited>\n <child></child>\n </inherited>\n"
                + "<reset xml:space=\"default\">\n <inherited>\n <child />\n </inherited>\n"
                + "<again xml:space=\"preserve\">\n <child />\n </again>\n </reset>\n</root>",
            "<r:root xmlns:r=\"urn:root\" xmlns=\"urn:default\" xmlns:p=\"urn:props\" p:key=\"é &amp; &quot;\">"
                + "\n <r:child></r:child>\n <child xmlns=\"\"><leaf /></child>\n</r:root>"
        }.Select(xml => XElement.Parse(xml, LoadOptions.PreserveWhitespace)).Concat(new[]
        {
            new XElement("root", new XText(string.Empty)),
            new XElement("root", new XText(string.Empty), new XComment("keep"), new XText(string.Empty)),
            new XElement("root", new XText(" before\r\n"), new XComment("keep"), new XText("after "))
        }).ToArray();

        foreach (var input in inputs)
        {
            var before = input.ToString(SaveOptions.DisableFormatting);
            var changed = false;
            input.Changed += (_, _) => changed = true;
            var expected = PreviousStructuralXml(input);
            var actual = Canonical(input);
            CollectionAssert.AreEqual(System.Text.Encoding.UTF8.GetBytes(expected),
                System.Text.Encoding.UTF8.GetBytes(actual), before);
            Assert.AreEqual(before, input.ToString(SaveOptions.DisableFormatting), "Input XML changed.");
            Assert.IsFalse(changed, "Normalization must only mutate its detached copy.");
        }

        Assert.AreEqual(Canonical(inputs[0]), Canonical(inputs[1]), "Empty tag spellings must remain equivalent.");

        string Canonical(XElement input) => (string)structuralXml.Invoke(null, new object[] { input })!;

        // Frozen compatibility oracle from 69005c8e197c809a05bf900255d2671b2a58af63.
        static string PreviousStructuralXml(XElement root)
        {
            var copy = new XElement(root);
            Normalize(copy, false);
            return copy.ToString(SaveOptions.DisableFormatting);

            static void Normalize(XElement element, bool preserve)
            {
                preserve = (string?)element.Attribute(XNamespace.Xml + "space") switch
                {
                    "preserve" => true,
                    "default" => false,
                    _ => preserve
                };
                if (!preserve && element.HasElements
                    && !element.Nodes().OfType<XText>().Any(t => t is XCData || !string.IsNullOrWhiteSpace(t.Value)))
                    foreach (var text in element.Nodes().OfType<XText>().ToArray()) text.Remove();
                foreach (var child in element.Elements()) Normalize(child, preserve);
                if (!element.Nodes().Any()) element.RemoveNodes();
            }
        }
    }

    [TestMethod]
    public void Owned_gear_improvement_digest_matches_previous_sequence_without_mutating_or_adopting_inputs()
    {
        var originals = new[]
        {
            "<character />",
            "<character></character>",
            "<character xml:space=\"preserve\"></character>",
            "<character>\n <improvements />\n <improvements><old /></improvements>\n"
                + " <name>Runner é &amp; text</name>\n <empty></empty>\n</character>",
            "<character> before <weapons>\n <weapon><name>Pistol</name></weapon>\n </weapons> after "
                + "<!--keep--><![CDATA[ \t ]]><?retained value?><improvements><old /></improvements>"
                + "<nested><improvements><keep /></improvements></nested></character>",
            "<character xml:space=\"preserve\" xmlns:p=\"urn:props\" p:key=\"é &amp; &quot;\">\n"
                + " <p:improvements><p:keep /></p:improvements>\n"
                + " <reset xml:space=\"default\">\n <empty></empty>\n <leaf> \t </leaf>\n"
                + " <again xml:space=\"preserve\">\n <child />\n </again>\n </reset>\n</character>"
        };

        foreach (var originalXml in originals)
        foreach (var includeEffects in new[] { false, true })
        foreach (var attachOriginal in new[] { false, true })
        {
            var original = XElement.Parse(originalXml, LoadOptions.PreserveWhitespace);
            var source = attachOriginal ? new XElement("source", original) : original;
            var originalParent = original.Parent;
            XElement[] effects = includeEffects
                ? new[]
                {
                    XElement.Parse("<improvement>\n <empty></empty>\n <value>2</value>\n</improvement>",
                        LoadOptions.PreserveWhitespace),
                    XElement.Parse("<improvement xml:space=\"preserve\"> before <value>3</value> after "
                        + "<!--keep--><![CDATA[ \t ]]><?retained value?>"
                        + "<reset xml:space=\"default\">\n <empty></empty>\n </reset></improvement>",
                        LoadOptions.PreserveWhitespace),
                    new XElement("improvement", new XText(string.Empty))
                }
                : Array.Empty<XElement>();
            var sourceBefore = source.ToString(SaveOptions.DisableFormatting);
            var effectsBefore = effects.Select(effect => effect.ToString(SaveOptions.DisableFormatting)).ToArray();
            var sourceChanged = false;
            var effectsChanged = false;
            source.Changed += (_, _) => sourceChanged = true;
            foreach (var effect in effects) effect.Changed += (_, _) => effectsChanged = true;

            var expected = PreviousDigest(original, effects);
            var actual = CharacterCreationOwnedGearGraph1233.GraphDigestWithImprovements(original, effects);

            Assert.AreEqual(expected, actual,
                $"{originalXml}; includeEffects={includeEffects}; attachOriginal={attachOriginal}");
            Assert.AreEqual(sourceBefore, source.ToString(SaveOptions.DisableFormatting), "Source XML changed.");
            Assert.AreSame(originalParent, original.Parent, "The original parent must not change.");
            Assert.IsFalse(sourceChanged, "Digest calculation must only mutate its detached copy.");
            CollectionAssert.AreEqual(effectsBefore,
                effects.Select(effect => effect.ToString(SaveOptions.DisableFormatting)).ToArray(),
                "Effect XML changed.");
            Assert.IsFalse(effectsChanged, "Effects must be copied before normalization.");
            foreach (var effect in effects)
            {
                Assert.IsNull(effect.Parent, "A detached effect must not be adopted.");
                Assert.IsNull(effect.Document, "A detached effect must not be attached to a document.");
            }
        }

        // Exact stock reconciliation sequence from da23e7753a91dc3805e96ddd71fda4cbf1613f99.
        static string PreviousDigest(XElement root, IEnumerable<XElement> effects)
        {
            var expected = new XElement(root);
            expected.Elements("improvements").Remove();
            expected.Add(new XElement("improvements", effects.Select(row => new XElement(row))));
            return CharacterCreationOwnedGearGraph1233.GraphDigest(expected);
        }
    }

    internal static DurableSessionPlayService CreateNativePlayService4731(FileSessionLedgerStore journal,
        FileWorkspaceStore store, ICharacterSourceDataResolver sources)
        => new(journal, new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(),
            new ReadbackProfiles1601(), sources, new WorkspaceSessionPlaySource(store, sources)));

    private static (FileWorkspaceStore Store, WorkspaceStoredDocument Saved, Guid AmmunitionSource)
        CreateManualPistol(CharacterCreationFinalizationServiceTests.ReadyContext fixture, bool buyAmmunition,
            string buildMethod)
    {
        var manual = new CharacterCreationLoadoutService(fixture.Store, fixture.Resolver);
        var prepared = manual.Prepare(fixture.WorkspaceId);
        Assert.IsNotNull(prepared.Value, string.Join(",", prepared.Blockers));
        var loadout = prepared.Value;
        var pistol = loadout.Inputs.Authority.Options.Single(row =>
            row.OptionId == "weapon:676660a2-3320-4b4a-acaf-f645f2ba6cd7");
        Assert.IsTrue(pistol.IsSelectable, string.Join(",", pistol.Blockers));
        Assert.AreEqual(CharacterCreationLoadoutKinds.Weapon, pistol.Kind);
        Assert.AreEqual("Light Pistols", pistol.Category);
        var selections = new CharacterCreationLoadoutSelections([new(pistol.OptionId, 1)], []);
        var preview = manual.Preview(new(loadout.Inputs.Binding, loadout.Inputs.SnapshotDigest, selections));
        Assert.IsNotNull(preview.Value, string.Join(",", preview.Blockers));
        var purchased = manual.Confirm(new(preview.Value.Request, preview.Value.PreviewDigest,
            "first-play-manual-light-pistol", true));
        Assert.IsNotNull(purchased.Value, string.Join(",", purchased.Blockers));
        Finalize(fixture);

        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
        var saved = store.Get(fixture.WorkspaceId).Value!;
        var character = XElement.Parse(saved.Document.Content);
        Assert.AreEqual("sr5", saved.Document.RulesetId);
        Assert.AreEqual("SR5", character.Element("gameedition")!.Value);
        Assert.AreEqual(buildMethod, character.Element("buildmethod")!.Value);
        Assert.AreEqual("True", character.Element("created")!.Value);
        Assert.IsFalse(character.Elements("gears").Elements().Any());
        Assert.AreEqual("Colt America L36",
            character.Element("weapons")!.Elements("weapon").Single().Element("name")!.Value);
        Assert.AreEqual(pistol.SourceId.ToString("D"),
            character.Element("weapons")!.Elements("weapon").Single().Element("sourceid")!.Value);
        Assert.AreEqual(0L, saved.LocalHistory!.ImportedThroughRevision);
        Assert.IsNull(saved.LocalHistory.LastRestore);

        Guid ammunitionSource = Guid.Empty;
        if (buyAmmunition)
        {
            var purchases = new CharacterCareerGearPurchaseService(store, fixture.Resolver);
            var catalog = purchases.QueryCatalog(OwnerScope.LocalSingleUser, new(saved.Id, saved.ContentRevision));
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Available, catalog.Outcome,
                string.Join(",", catalog.Blockers));
            var ammunition = catalog.Catalog!.Rows.Single(row => row.Name == "Ammo: Regular Ammo");
            ammunitionSource = ammunition.SourceId;
            Assert.IsTrue(ammunition.Supported, string.Join(",", ammunition.Blockers));
            Assert.IsNotNull(ammunition.Selection);
            var category = ammunition.AmmunitionChoices!.Single(choice => choice.WeaponCategory == pistol.Category);
            var request = new CharacterCareerGearPurchaseRequest(saved.Id, Guid.NewGuid(), ammunition.SourceId,
                ammunition.Ratings!.Minimum, 10m, new DateTime(2080, 1, 1)) { Ammunition = category };
            var quote = purchases.Preview(OwnerScope.LocalSingleUser, request, ammunition.Selection);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Available, quote.Outcome, quote.Error);
            Assert.IsNotNull(quote.Preview);
            var result = purchases.Commit(OwnerScope.LocalSingleUser, quote.Preview.Command with
            {
                ExplicitlyConfirmed = true,
                ExpectedPreviewDigest = quote.Preview.PreviewDigest
            });
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Applied, result.Outcome, result.Error);
            saved = store.Get(saved.Id).Value!;
            var gear = XElement.Parse(saved.Document.Content).Element("gears")!.Elements("gear").Single();
            Assert.AreEqual(ammunition.SourceId.ToString("D"), gear.Element("sourceid")!.Value);
            Assert.AreEqual(pistol.Category, gear.Element("extra")!.Value);
            Assert.HasCount(1, saved.Document.AuxiliaryState.CharacterCareerGearPurchaseReceipts!);
        }

        Assert.AreEqual(saved.ContentRevision, saved.SavedRevision);
        return (store, saved, ammunitionSource);
    }

    [TestMethod]
    public void Current_environment_rejects_unproven_imported_ammunition_with_empty_or_malformed_extra()
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(
            includeGearReview: true, includeNonEmptyPurchases: false,
            buildMethod: CharacterCreationBuildMethods.Priority);
        var (store, saved, _) = CreateManualPistol(fixture, buyAmmunition: true, CharacterCreationBuildMethods.Priority);
        string savedXml = saved.Document.Content;
        string savedAuxiliary = JsonSerializer.Serialize(saved.Document.AuxiliaryState);

        // Bind the unchanged .chum5 bytes through ordinary versioned import capture,
        // without inheriting completion or purchase receipts from the original workspace.
        var imported = new WorkspaceStoredDocument(new(Guid.NewGuid().ToString("N")),
            new WorkspaceDocument(savedXml, "sr5"), 1, 1, DateTimeOffset.UnixEpoch);
        var provider = fixture.Resolver as ICharacterCreationRuleSourceCapture;
        Assert.IsNotNull(provider);
        Assert.IsTrue(provider.TryCaptureChummer5aRuleSources(savedXml,
            Chummer5aLegacyImportCompatibility.ProfileV2, out var initialCapture, out _));
        Assert.IsNotNull(initialCapture);
        Assert.AreEqual(Chummer5aLegacyImportCompatibility.ProfileV2, initialCapture.CompatibilityProfile);
        var current = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(
            imported, initialCapture, fixture.Queries);
        Assert.IsNotNull(current);
        Assert.AreEqual(CharacterCurrentRuleStage.Career, current.Stage);
        var capture = initialCapture.RecaptureCurrentEnvironment(savedXml,
            current.SemanticsProfile, current.SemanticsFingerprint);
        Assert.IsNotNull(capture);
        var accepted = CharacterCurrentRuleEnvironmentAdmission.AdmitCurrentEnvironment(
            imported, capture, fixture.Queries);
        Assert.IsNotNull(accepted.Execution, string.Join(",", accepted.Blockers));

        foreach (string shape in new[] { "empty", "missing", "whitespace", "nested" })
        {
            var character = XElement.Parse(savedXml, LoadOptions.PreserveWhitespace);
            var extra = character.Element("gears")!.Elements("gear").Single().Element("extra")!;
            Assert.AreEqual("Light Pistols", extra.Value, shape);
            switch (shape)
            {
                case "empty": extra.ReplaceWith(new XElement("extra")); break;
                case "missing": extra.Remove(); break;
                case "whitespace": extra.Value = " \t\r\n"; break;
                case "nested":
                    extra.ReplaceWith(new XElement("extra", new XElement("category", "Light Pistols")));
                    break;
            }
            string xml = character.ToString(SaveOptions.DisableFormatting);
            var candidate = imported with
            {
                Document = imported.Document with { State = imported.Document.State with { Payload = xml } }
            };
            var recaptured = capture.RecaptureCurrentEnvironment(xml,
                current.SemanticsProfile, current.SemanticsFingerprint);
            Assert.IsNotNull(recaptured, shape);
            Assert.AreEqual(capture.RequiredPackageSetDigest, recaptured.RequiredPackageSetDigest, shape);
            var observed = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(
                candidate, recaptured, fixture.Queries);
            Assert.IsNotNull(observed, shape);
            Assert.AreEqual(current.SemanticsProfile, observed.SemanticsProfile, shape);
            Assert.AreEqual(current.SemanticsFingerprint, observed.SemanticsFingerprint, shape);
            var rejected = CharacterCurrentRuleEnvironmentAdmission.AdmitCurrentEnvironment(
                candidate, recaptured, fixture.Queries);
            Assert.IsNull(rejected.Execution, shape);
            Assert.IsTrue(rejected.Blockers.Count > 0, shape);
        }

        var after = store.Get(saved.Id).Value!;
        Assert.AreEqual(savedXml, after.Document.Content);
        Assert.AreEqual(savedAuxiliary, JsonSerializer.Serialize(after.Document.AuxiliaryState));
        Assert.AreEqual(saved.ContentRevision, after.ContentRevision);
        Assert.AreEqual(saved.SavedRevision, after.SavedRevision);
    }

    [TestMethod]
    public void Sum_to_ten_weapon_proof_cannot_enable_stock_armor()
    {
        var graph = XElement.Parse("<character><weapons><weapon/></weapons><armors/></character>");
        Assert.IsTrue(CharacterSheetOwnerGraph.IsWeaponInventoryWithoutArmor5696(graph));
        graph.Element("armors")!.Add(new XElement("armor", new XElement("armor", 12)));
        Assert.IsFalse(CharacterSheetOwnerGraph.IsWeaponInventoryWithoutArmor5696(graph));
        graph.Element("armors")!.RemoveNodes();
        graph.Add(new XElement("armors", new XElement("armor")));
        Assert.IsFalse(CharacterSheetOwnerGraph.IsWeaponInventoryWithoutArmor5696(graph));
        graph.Elements("armors").Remove();
        graph.Element("weapons")!.RemoveNodes();
        Assert.IsFalse(CharacterSheetOwnerGraph.IsWeaponInventoryWithoutArmor5696(graph));
    }

    [TestMethod]
    public void Native_manual_weapon_methods_require_a_supported_ranked_method()
    {
        Assert.IsTrue(CharacterSheetOwnerGraph.SupportsNativeWeaponMethod(CharacterCreationBuildMethods.Priority));
        Assert.IsTrue(CharacterSheetOwnerGraph.SupportsNativeWeaponMethod(CharacterCreationBuildMethods.SumToTen));
        foreach (string method in new[] { "", "Priority ", "priority", "SumToTen ", "Karma", "LifeModules", "UnknownNativeMethod" })
            Assert.IsFalse(CharacterSheetOwnerGraph.SupportsNativeWeaponMethod(method), method);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority, false)]
    [DataRow(CharacterCreationBuildMethods.Priority, true)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, false)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, true)]
    public void First_play_admits_native_manual_light_pistol_with_optional_before_run_ammunition(
        string buildMethod, bool buyAmmunition)
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(
            includeGearReview: true, includeNonEmptyPurchases: false,
            buildMethod: buildMethod);
        var (store, saved, _) = CreateManualPistol(fixture, buyAmmunition, buildMethod);
        var character = XElement.Parse(saved.Document.Content);
        string xmlBeforePlay = saved.Document.Content;
        string auxiliaryBeforePlay = JsonSerializer.Serialize(saved.Document.AuxiliaryState);
        var owners = new ReadbackOwners1414();
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var journal = new FileSessionLedgerStore(fixture.Directory);
            Assert.IsNull(journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader?.ReadOrigin()));
            var source = new WorkspaceSessionPlaySource(store, fixture.Resolver);
            var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(),
                new ReadbackProfiles1601(), fixture.Resolver, source);
            var play = new DurableSessionPlayService(journal, resolver).WithOwnerLease(owners, stamp, lease!);
            var projection = play.GetCharacterProjection(stamp.Owner, saved.Id.Value);
            Assert.IsNull(projection.Failure, projection.Failure?.Code);
            Assert.IsNotNull(projection.Payload);
            Assert.HasCount(0, projection.Payload.Overlay.Play!.History);
            var origin = journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader?.ReadOrigin());
            Assert.IsNotNull(origin);
            string originBeforeRejection = JsonSerializer.Serialize(origin);

            var deniedCodecs = new NoAmbientManualWeapons();
            var display = store.GetCurrentDisplayWeapons(owners, stamp, lease!, saved.Id, deniedCodecs);
            Assert.IsTrue(display.Success, display.Error);
            Assert.AreEqual(0, deniedCodecs.Attempts);
            Assert.IsNotNull(display.Value);
            var activeWeapon = display.Value.Weapons.Single();
            Assert.AreEqual("Colt America L36", activeWeapon.Name);
            Assert.AreEqual(character.Element("weapons")!.Element("weapon")!.Element("guid")!.Value,
                activeWeapon.Guid);
            if (buyAmmunition)
            {
                source.ReadCurrent5699(owners, stamp, lease!, saved.Id.Value,
                    (observed, _, _, _) =>
                    {
                        // Native Career does not supply an imported-runner context in this callback.
                        var admitted = NativeSessionPlayInitialization.Capture(
                            observed, fixture.Resolver, Chummer5aLegacyImportCompatibility.ProfileV2);
                        var current = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(
                            observed, admitted, fixture.Queries);
                        Assert.IsNotNull(current);
                        var invalidCharacter = XElement.Parse(observed.Document.Content);
                        var gear = invalidCharacter.Element("gears")!.Elements("gear").Single();
                        Assert.AreEqual("Light Pistols", gear.Element("extra")!.Value);
                        Guid ammunitionSourceId = Guid.Parse(gear.Element("sourceid")!.Value);
                        gear.Element("extra")!.Value = "invalid-ammunition-weapon-category";
                        string invalidXml = invalidCharacter.ToString(SaveOptions.DisableFormatting);
                        var invalid = observed with
                        {
                            Document = observed.Document with
                            {
                                State = observed.Document.State with { Payload = invalidXml }
                            }
                        };
                        var capture = current.Capture.RecaptureCurrentEnvironment(invalidXml,
                            current.SemanticsProfile, current.SemanticsFingerprint);
                        Assert.IsNotNull(capture, "The category change must retain otherwise valid source inputs.");
                        Assert.AreEqual(current.RequiredPackageSetDigest, capture.RequiredPackageSetDigest);
                        var candidate = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(
                            invalid, capture, fixture.Queries);
                        Assert.IsNotNull(candidate);
                        Assert.AreEqual(current.SemanticsProfile, candidate.SemanticsProfile);
                        Assert.AreEqual(current.SemanticsFingerprint, candidate.SemanticsFingerprint);
                        var materialized = capture.CreateCurrentEnvironmentResolution(
                            candidate.SemanticsProfile, candidate.SemanticsFingerprint);
                        Assert.IsNotNull(materialized);
                        var retainedSource = materialized.Resolver.TryCreateContext(invalidXml);
                        Assert.IsNotNull(retainedSource);
                        Assert.IsTrue(retainedSource.TryResolveCareerGearPurchaseSource(ammunitionSourceId,
                            out var ammunitionSource));
                        Assert.IsNotNull(ammunitionSource);
                        Assert.AreEqual("Ammo: Regular Ammo",
                            XElement.Parse(ammunitionSource.SourceXml).Element("name")!.Value);
                        var rejected = CharacterCurrentRuleEnvironmentAdmission.AdmitCurrentEnvironment(
                            invalid, capture, fixture.Queries);
                        Assert.IsNull(rejected.Execution, "An unknown ammunition weapon category must refuse admission.");
                        Assert.IsTrue(rejected.Blockers.Count > 0);
                        Assert.IsTrue(current.IsUnchanged);
                        return ReadbackAuthority1414();
                    });
            }

            Assert.AreEqual(originBeforeRejection, JsonSerializer.Serialize(
                journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader?.ReadOrigin())));
            Assert.HasCount(0, journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadOperations()));
        }

        // First Play bound private source authority. Ordinary Get must stay unavailable.
        Assert.IsNull(store.Get(saved.Id).Value);
        var after = store.WithCurrentRuleEnvironment(owners, stamp, saved.Id, (observed, _) => observed);
        Assert.AreEqual(xmlBeforePlay, after.Document.Content);
        Assert.AreEqual(auxiliaryBeforePlay, JsonSerializer.Serialize(after.Document.AuxiliaryState));
        Assert.AreEqual(saved.ContentRevision, after.ContentRevision);
        Assert.AreEqual(saved.SavedRevision, after.SavedRevision);
        // First Play freezes the saved snapshot in the activation receipt.
        Assert.AreEqual(saved.ContentRevision, after.LocalHistory!.ImportedThroughRevision);
        Assert.IsNotNull(after.LocalHistory.LastRestore);
        Assert.AreEqual(saved.ContentRevision, after.LocalHistory.LastRestore.ContentRevision);
        Assert.AreEqual(after.LocalHistory.ImportedSnapshotDigest, after.LocalHistory.LastRestore.SnapshotDigest);
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Native_manual_purchased_ammunition_reload_settles_once_and_reopens_without_dispatch(string buildMethod)
        => VerifyNativeAmmunitionCheckpoint(buildMethod, CheckpointInterruption.None);

    [TestMethod]
    public void Native_ammunition_checkpoint_recovers_a_lost_commit_result_in_fresh_stores_without_another_commit()
        => VerifyNativeAmmunitionCheckpoint(CharacterCreationBuildMethods.Priority, CheckpointInterruption.AfterCommit);

    [TestMethod]
    public void Native_ammunition_checkpoint_interrupted_after_intent_keeps_the_original_pending_without_resubmission()
        => VerifyNativeAmmunitionCheckpoint(CharacterCreationBuildMethods.Priority, CheckpointInterruption.AfterIntent);

    [TestMethod]
    public void Native_ammunition_preflight_checkpoint_recovers_after_commit_without_replaying()
        => VerifyNativeAmmunitionCheckpoint(CharacterCreationBuildMethods.Priority, CheckpointInterruption.AfterCommit,
            usePreflightInterruption: true);

    [TestMethod]
    public void Native_ammunition_preflight_checkpoint_interrupted_after_intent_stays_pending_without_replaying()
        => VerifyNativeAmmunitionCheckpoint(CharacterCreationBuildMethods.Priority, CheckpointInterruption.AfterIntent,
            usePreflightInterruption: true);

    private enum CheckpointInterruption { None, AfterIntent, AfterCommit }

    [TestMethod]
    public void Native_ammunition_preflight_owner_generation_change_before_admission_refuses_without_intent()
        => VerifyNativeAmmunitionCheckpoint(CharacterCreationBuildMethods.Priority, CheckpointInterruption.None,
            usePreflightInterruption: true, changeOwnerGeneration: true);

    [TestMethod]
    public void Native_ammunition_preflight_owner_generation_change_after_intent_keeps_original_pending()
        => VerifyNativeAmmunitionCheckpoint(CharacterCreationBuildMethods.Priority, CheckpointInterruption.AfterIntent,
            usePreflightInterruption: true, changeOwnerGeneration: true);

    [TestMethod]
    public void Native_ammunition_preflight_owner_generation_change_after_replacement_recovers_original_once()
        => VerifyNativeAmmunitionCheckpoint(CharacterCreationBuildMethods.Priority, CheckpointInterruption.AfterCommit,
            usePreflightInterruption: true, changeOwnerGeneration: true);

    [TestMethod]
    public void Native_ammunition_preflight_owner_generation_change_after_intent_nonthrowing_guard_keeps_original_pending()
        => VerifyNativeAmmunitionCheckpoint(CharacterCreationBuildMethods.Priority, CheckpointInterruption.AfterIntent,
            usePreflightInterruption: true, changeOwnerGeneration: true, nonthrowingOwnerChange: true);

    [TestMethod]
    public void Native_ammunition_preflight_owner_generation_change_after_replacement_nonthrowing_guard_recovers_original_once()
        => VerifyNativeAmmunitionCheckpoint(CharacterCreationBuildMethods.Priority, CheckpointInterruption.AfterCommit,
            usePreflightInterruption: true, changeOwnerGeneration: true, nonthrowingOwnerChange: true);

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority, null)]
    [DataRow(CharacterCreationBuildMethods.SumToTen, null)]
    [DataRow(CharacterCreationBuildMethods.Priority, "record")]
    [DataRow(CharacterCreationBuildMethods.Priority, "current-source")]
    public void Native_ammunition_second_transfer_reauthenticates_before_and_keeps_after_fresh(
        string buildMethod, string? drift)
        => VerifyNativeAmmunitionCheckpoint(buildMethod, CheckpointInterruption.None,
            verifySecondTransfer: true, drift: drift);

    [TestMethod]
    public void Native_ammunition_preflight_rejects_reuse_after_failure_or_close()
    {
        int calls = 0;
        SessionConditionTransferCommit Fail(SessionConditionTransferBinding _)
        {
            ++calls;
            throw new InvalidDataException("Stale state");
        }

        // A failed validation consumes the grant, even if a store catches the exception.
        var attempted = new SessionConditionTransferPreflight("test", Fail);
        Assert.ThrowsExactly<InvalidDataException>(() => attempted.Admit(null!));
        Assert.ThrowsExactly<SessionPlayException>(() => attempted.Admit(null!));
        var abandoned = new SessionConditionTransferPreflight("test", Fail);
        abandoned.Close();
        Assert.ThrowsExactly<SessionPlayException>(() => abandoned.Admit(null!));
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public void Native_ammunition_preflight_rejects_other_threads_and_publishes_once_on_issuing_thread()
    {
        int preparations = 0, publications = 0;
        var intent = new SessionConditionTransferIntent(null!, DateTimeOffset.UnixEpoch);
        var preflight = new SessionConditionTransferPreflight("test", _ =>
        {
            ++preparations;
            return new SessionConditionTransferCommit(intent, published =>
            {
                ++publications;
                Assert.AreEqual(JsonSerializer.Serialize(intent), JsonSerializer.Serialize(published));
            });
        });
        try
        {
            Assert.IsInstanceOfType<SessionPlayException>(RunAmmunitionGrantOnOtherThread(() => preflight.Admit(null!)));
            Assert.AreEqual(0, preparations);
            var admission = preflight.Admit(null!);
            Assert.ThrowsExactly<SessionPlayException>(() => preflight.Admit(null!));
            Assert.AreEqual(1, preparations);
            Assert.IsInstanceOfType<SessionPlayException>(RunAmmunitionGrantOnOtherThread(admission.PublishIntent));
            Assert.AreEqual(0, publications);
            admission.PublishIntent();
            Assert.AreEqual(1, publications);
            Assert.ThrowsExactly<SessionPlayException>(admission.PublishIntent);
            preflight.Close();
            Assert.ThrowsExactly<SessionPlayException>(admission.PublishIntent);
            Assert.AreEqual(1, publications);
        }
        finally { preflight.Close(); }
    }

    [TestMethod]
    public void Native_ammunition_preflight_close_revokes_unpublished_issued_grant()
    {
        int publications = 0;
        var preflight = new SessionConditionTransferPreflight("test", _ =>
            new SessionConditionTransferCommit(new(null!, DateTimeOffset.UnixEpoch), published => ++publications));
        var admission = preflight.Admit(null!);
        preflight.Close();
        preflight.Close();
        Assert.ThrowsExactly<SessionPlayException>(admission.PublishIntent);
        Assert.IsInstanceOfType<SessionPlayException>(RunAmmunitionGrantOnOtherThread(admission.PublishIntent));
        Assert.ThrowsExactly<SessionPlayException>(() => preflight.Admit(null!));
        Assert.AreEqual(0, publications);
    }

    [TestMethod]
    public void Native_ammunition_preflight_close_during_admission_revokes_the_returned_grant()
    {
        int publications = 0;
        var admission = new SessionConditionTransferCommit(new(null!, DateTimeOffset.UnixEpoch), _ => ++publications);
        SessionConditionTransferPreflight? preflight = null;
        preflight = new SessionConditionTransferPreflight("test", _ =>
        {
            preflight!.Close();
            return admission;
        });
        Assert.ThrowsExactly<SessionPlayException>(() => preflight.Admit(null!));
        Assert.ThrowsExactly<SessionPlayException>(admission.PublishIntent);
        Assert.AreEqual(0, publications);
    }

    private static Exception? RunAmmunitionGrantOnOtherThread(Action action)
    {
        Exception? failure = null;
        var thread = new System.Threading.Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.Start();
        thread.Join();
        return failure;
    }

    private sealed class LeasedCheckpointProbe(WorkspaceSessionConditionTransferStore store,
        bool allowFirstCommit = true, CheckpointInterruption interruptAt = CheckpointInterruption.None,
        Action? beforeAdmission = null, Action? afterCommit = null)
        : ISessionConditionTransferPreflightStore
    {
        public int Preflights { get; private set; }
        public int LookupCount { get; private set; }
        public int CommittedAuthorityReads { get; private set; }
        public SessionConditionTransferBinding Read(OwnerScope owner, string id)
            => throw new AssertFailedException("Confirm loaded the workspace twice.");
        public SessionConditionTransferCanonicalReceipt? Lookup(OwnerScope owner, string id, string operationId)
        {
            ++LookupCount;
            return store.Lookup(owner, id, operationId);
        }
        public SessionConditionTransferCanonicalReceipt Commit(OwnerScope owner, string id, SessionConditionTransferCommit admission)
            => throw new AssertFailedException("Leased commit was bypassed.");
        public SessionConditionTransferCanonicalReceipt CommitReviewed(OwnerScope owner, string id,
            SessionConditionTransferPreflight preflight)
        {
            ++Preflights;
            Assert.IsTrue(allowFirstCommit && Preflights == 1, "Recovery must never resubmit a leased checkpoint.");
            beforeAdmission?.Invoke();
            var result = store.CommitReviewed(owner, id, preflight);
            Assert.ThrowsExactly<SessionPlayException>(() => preflight.Admit(null!));
            afterCommit?.Invoke();
            if (interruptAt == CheckpointInterruption.AfterCommit)
                throw new IOException("Test interruption after leased canonical publication.");
            return result;
        }
        public SessionPlayAuthority ReadCommittedAuthority(OwnerScope owner, string id, SessionConditionTransferCanonicalReceipt receipt)
        {
            ++CommittedAuthorityReads;
            return store.ReadCommittedAuthority(owner, id, receipt);
        }
    }

    private sealed class CheckpointStoreProbe(ISessionConditionTransferStore store, bool allowFirstCommit,
        CheckpointInterruption interruptAt = CheckpointInterruption.None)
        : ISessionConditionTransferStore
    {
        public int CommitCount { get; private set; }
        public int LookupCount { get; private set; }

        public SessionConditionTransferBinding Read(OwnerScope owner, string id) => store.Read(owner, id);

        public SessionConditionTransferCanonicalReceipt? Lookup(OwnerScope owner, string id, string operationId)
        {
            LookupCount++;
            return store.Lookup(owner, id, operationId);
        }

        public SessionConditionTransferCanonicalReceipt Commit(OwnerScope owner, string id, SessionConditionTransferCommit admission)
        {
            CommitCount++;
            Assert.IsTrue(allowFirstCommit && CommitCount == 1, "Recovery must never resubmit a checkpoint.");
            if (interruptAt == CheckpointInterruption.AfterIntent)
            {
                // Use both real stores. Fail at the boundary between publishing the
                // journal intent and replacing the runner, while its lease is held.
                var interrupted = new SessionConditionTransferCommit(admission.Intent, _ =>
                {
                    admission.PublishIntent();
                    throw new IOException("Test interruption after intent publication.");
                }, admission.Continuation5712);
                return store.Commit(owner, id, interrupted);
            }
            store.Commit(owner, id, admission);
            // The real record and original receipt are durable. The journal
            // still contains only its intent when the caller loses the result.
            throw new IOException("Test interruption after canonical publication.");
        }

        public SessionPlayAuthority ReadCommittedAuthority(OwnerScope owner, string id, SessionConditionTransferCanonicalReceipt receipt)
            => store.ReadCommittedAuthority(owner, id, receipt);
    }

    private sealed class AmmunitionCheckpointIntentFault(string recordPath, byte[] original, Action? afterIntent = null,
        bool throwAfterIntent = true)
        : IFileWorkspaceStoreFaultInjector
    {
        public int Hits { get; private set; }
        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        {
            if (stage != FileWorkspaceStoreFaultStage.AfterTempFileFlushed
                || !string.Equals(Path.GetFullPath(recordPath), targetPath, StringComparison.Ordinal)) return;
            ++Hits;
            Assert.AreEqual(1, Hits, "The pending checkpoint must never reach publication again.");
            CollectionAssert.AreEqual(original, File.ReadAllBytes(targetPath));
            Assert.IsTrue(File.Exists(tempPath), "The real replacement must be staged before interruption.");
            afterIntent?.Invoke();
            if (throwAfterIntent)
                throw new IOException("Test interruption after leased intent and before canonical replacement.");
        }
    }

    private void VerifyNativeAmmunitionCheckpoint(string buildMethod, CheckpointInterruption interruptAt,
        bool verifySecondTransfer = false, string? drift = null, bool usePreflightInterruption = false,
        bool changeOwnerGeneration = false, bool nonthrowingOwnerChange = false)
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(
            includeGearReview: true, includeNonEmptyPurchases: false,
            buildMethod: buildMethod);
        var (store, saved, ammunitionSource) = CreateManualPistol(fixture, buyAmmunition: true, buildMethod: buildMethod);
        Assert.IsNull(saved.Document.AuxiliaryState.SessionConditionTransfers);
        Assert.IsNull(saved.Document.AuxiliaryState.SessionPlaySettlement5712);
        var character = XElement.Parse(saved.Document.Content);
        var savedWeapon = character.Element("weapons")!.Elements("weapon").Single();
        var savedGear = character.Element("gears")!.Elements("gear").Single();
        Assert.AreEqual(10m, decimal.Parse(savedGear.Element("qty")!.Value,
            System.Globalization.CultureInfo.InvariantCulture));
        Assert.IsNull(savedWeapon.Element("clips"));
        Guid weaponId = Guid.Parse(savedWeapon.Element("guid")!.Value);
        Guid gearId = Guid.Parse(savedGear.Element("guid")!.Value);
        Assert.AreNotEqual(Guid.Empty, weaponId);
        Assert.AreNotEqual(Guid.Empty, gearId);
        Assert.AreNotEqual(weaponId, gearId);

        var owners = new ReadbackOwners1414();
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (var initialLease = lease)
        {
            var journal = new FileSessionLedgerStore(fixture.Directory);
            Assert.IsNull(journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader?.ReadOrigin()));
            var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(),
                new ReadbackProfiles1601(), fixture.Resolver, new WorkspaceSessionPlaySource(store, fixture.Resolver));
            var play = new DurableSessionPlayService(journal, resolver).WithOwnerLease(owners, stamp, lease!);
            var initial = play.GetCharacterProjection(stamp.Owner, saved.Id.Value);
            Assert.IsNull(initial.Failure, initial.Failure?.Code);
            Assert.IsNotNull(initial.Payload);
            var frame = initial.Payload.Overlay;
            Assert.HasCount(0, frame.Play!.History);
            AssertManualAmmo(frame.Play.Ammunition, 0);
            var fire = frame.Play.Weapons.Single();
            Assert.AreEqual(weaponId, fire.Identity.WeaponId);
            var feed = frame.Play.Ammunition!.Weapons.Single().Feeds.Single();
            Assert.IsTrue(feed.Capacity >= 6);
            var origin = journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadOrigin());
            Assert.IsNotNull(origin);
            string originJson = JsonSerializer.Serialize(origin);
            var enrolled = store.WithCurrentRuleEnvironment(owners, stamp, saved.Id, (observed, _) => observed);
            Assert.AreEqual(saved.Document.Content, enrolled.Document.Content);
            Assert.AreEqual(JsonSerializer.Serialize(saved.Document.AuxiliaryState),
                JsonSerializer.Serialize(enrolled.Document.AuxiliaryState));
            Assert.AreEqual(saved.ContentRevision, enrolled.ContentRevision);
            Assert.AreEqual(saved.SavedRevision, enrolled.SavedRevision);
            Assert.IsNotNull(enrolled.LocalHistory!.LastRestore);
            string recordPath = Directory.EnumerateFiles(fixture.Directory, saved.Id.Value + ".json",
                SearchOption.AllDirectories).Single();
            byte[] canonicalBeforeReload = File.ReadAllBytes(recordPath);

            var reload = new SessionPatchRequest(frame.OverlayId, frame.BaseCharacterVersion,
                [new("native-manual-ammo-reload-event", frame.OverlayId, frame.BaseCharacterVersion,
                    "native-manual-ammo-device", stamp.Owner.NormalizedValue, 1, SessionPlayEventTypes.WeaponReload,
                    new Dictionary<string, RulesetCapabilityValue>
                    {
                        ["weaponId"] = new("string", StringValue: weaponId.ToString("D")),
                        ["gearId"] = new("string", StringValue: gearId.ToString("D")),
                        ["feed"] = new("string", StringValue: feed.Id),
                        ["rounds"] = new("integer", IntegerValue: 6),
                        ["kind"] = new("string", StringValue: nameof(SessionPlayAmmoTransferKind.Reload)),
                        ["revision"] = new("string", StringValue: fire.Revision),
                        ["ammoRevision"] = new("string", StringValue: frame.Play.Ammunition.Revision)
                    }, new DateTimeOffset(2080, 1, 1, 0, 0, 0, TimeSpan.Zero))])
            { OperationId = "native-manual-ammo-reload" };
            var reloadReview = play.PreviewCharacterAmmunition5701(stamp.Owner, saved.Id.Value, reload);
            Assert.IsNull(reloadReview.Failure, reloadReview.Failure?.Code);
            Assert.IsNotNull(reloadReview.Payload);
            AssertManualAmmo(reloadReview.Payload.Before, 0);
            AssertManualAmmo(reloadReview.Payload.After, 6);
            Assert.HasCount(0, journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadOperations()));
            CollectionAssert.AreEqual(canonicalBeforeReload, File.ReadAllBytes(recordPath));

            var reloaded = play.ConfirmCharacterAmmunition5701(stamp.Owner, saved.Id.Value, reloadReview.Payload, true);
            Assert.IsNull(reloaded.Failure, reloaded.Failure?.Code);
            Assert.IsNotNull(reloaded.Payload);
            AssertManualAmmo(reloaded.Payload.Play!.Ammunition, 6);
            Assert.HasCount(1, reloaded.Payload.Play.History);
            Assert.AreEqual(reload.Events.Single().EventId, reloaded.Payload.Play.History.Single().EventId);
            var operations = journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadOperations());
            Assert.HasCount(1, operations);
            Assert.AreEqual(reload.OperationId, operations.Single().Intent.OperationId);
            Assert.HasCount(1, operations.Single().Intent.Events);
            Assert.AreEqual(SessionPlayEventTypes.WeaponReload, operations.Single().Intent.Events.Single().EventType);
            Assert.IsNotNull(operations.Single().Result);
            Assert.IsNull(operations.Single().Result!.Failure);
            Assert.IsNotNull(operations.Single().Result!.Snapshot);
            string operationsJson = JsonSerializer.Serialize(operations);
            // Simulate a lost local result. A second confirmation of the original
            // operation must read the stored result without consuming another round.
            var repeated = play.ConfirmCharacterAmmunition5701(stamp.Owner, saved.Id.Value, reloadReview.Payload, true);
            Assert.IsNull(repeated.Failure, repeated.Failure?.Code);
            Assert.IsNotNull(repeated.Payload);
            AssertManualAmmo(repeated.Payload.Play!.Ammunition, 6);
            Assert.AreEqual(JsonSerializer.Serialize(reloaded.Payload), JsonSerializer.Serialize(repeated.Payload));
            Assert.AreEqual(operationsJson, JsonSerializer.Serialize(
                journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadOperations())));
            CollectionAssert.AreEqual(canonicalBeforeReload, File.ReadAllBytes(recordPath),
                "A confirmed local reload must leave the canonical save untouched until transfer.");

            int ownerChanges = 0;
            void ChangeOwnerGeneration()
            {
                Assert.AreEqual(0, ownerChanges++);
                // A real owner authority excludes transitions while its lease is held.
                // End that lease before advancing the existing test authority's generation.
                initialLease!.Dispose();
                ++owners.Generation;
                Assert.AreEqual(stamp.Owner, owners.Capture().Owner);
                Assert.AreEqual(stamp.AuthorityInstanceId, owners.Capture().AuthorityInstanceId);
                Assert.AreEqual(stamp.TransitionRevision + 1, owners.Capture().TransitionRevision);
                Assert.IsFalse(owners.TryAcquire(stamp, out var staleLease));
                Assert.IsNull(staleLease);
            }
            var intentFault = new AmmunitionCheckpointIntentFault(recordPath, canonicalBeforeReload,
                changeOwnerGeneration && interruptAt == CheckpointInterruption.AfterIntent ? ChangeOwnerGeneration : null,
                throwAfterIntent: !nonthrowingOwnerChange);
            var checkpointStore = usePreflightInterruption && interruptAt == CheckpointInterruption.AfterIntent
                ? FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries, intentFault)
                : store;
            var canonical = new WorkspaceSessionConditionTransferStore(checkpointStore, resolver, owners, stamp, lease!);
            var transferReview = play.ReviewConditionTransfer(stamp.Owner, saved.Id.Value,
                "native-manual-ammo-transfer", canonical);
            Assert.IsNull(transferReview.Failure, transferReview.Failure?.Code);
            Assert.IsNotNull(transferReview.Payload);
            Assert.IsNotNull(transferReview.Payload.Ammunition);
            AssertManualAmmo(transferReview.Payload.Ammunition.Before, 0);
            AssertManualAmmo(transferReview.Payload.Ammunition.After, 6);
            Assert.HasCount(1, transferReview.Payload.Ammunition.Operations);
            Assert.AreEqual(reload.OperationId, transferReview.Payload.Ammunition.Operations.Single().OperationId);
            Assert.HasCount(0, journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadConditionTransfers()));
            CollectionAssert.AreEqual(canonicalBeforeReload, File.ReadAllBytes(recordPath));
            if (interruptAt != CheckpointInterruption.None)
            {
                var reviewed = transferReview.Payload;
                var absent = play.InspectUnpublishedConditionTransfer(stamp.Owner, saved.Id.Value, reviewed, canonical);
                Assert.IsNull(absent.Failure, absent.Failure?.Code);
                Assert.AreEqual(new SessionConditionTransferAbsence(reviewed.OperationId, reviewed.Digest), absent.Payload);
                var mismatch = play.InspectUnpublishedConditionTransfer(stamp.Owner, saved.Id.Value,
                    reviewed with { Cursor = reviewed.Cursor + "x" }, canonical);
                Assert.IsNull(mismatch.Payload);
                Assert.IsNotNull(mismatch.Failure);

                string sidecar = recordPath + ".condition-originals.v1.json";
                Assert.IsFalse(Path.Exists(sidecar));
                Directory.CreateDirectory(sidecar);
                try
                {
                    var ambiguous = play.InspectUnpublishedConditionTransfer(stamp.Owner, saved.Id.Value, reviewed, canonical);
                    Assert.IsNull(ambiguous.Payload);
                    Assert.IsNotNull(ambiguous.Failure);
                    Assert.IsTrue(Directory.Exists(sidecar));
                }
                finally { Directory.Delete(sidecar); }

                string temporary = sidecar + ".tmp." + Guid.NewGuid().ToString("N");
                File.WriteAllText(temporary, "pending");
                try
                {
                    var pending = play.InspectUnpublishedConditionTransfer(stamp.Owner, saved.Id.Value, reviewed, canonical);
                    Assert.IsNull(pending.Payload);
                    Assert.IsNotNull(pending.Failure);
                    Assert.AreEqual("pending", File.ReadAllText(temporary));
                }
                finally { File.Delete(temporary); }
                Assert.HasCount(0, journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadConditionTransfers()));
                CollectionAssert.AreEqual(canonicalBeforeReload, File.ReadAllBytes(recordPath));
            }

            var interruption = new CheckpointStoreProbe(canonical, allowFirstCommit: true, interruptAt);
            var leased = new LeasedCheckpointProbe(canonical,
                interruptAt: usePreflightInterruption && !nonthrowingOwnerChange ? interruptAt : CheckpointInterruption.None,
                beforeAdmission: changeOwnerGeneration && interruptAt == CheckpointInterruption.None ? ChangeOwnerGeneration : null,
                afterCommit: changeOwnerGeneration && interruptAt == CheckpointInterruption.AfterCommit ? ChangeOwnerGeneration : null);
            var transferred = play.TransferCondition(stamp.Owner, saved.Id.Value, transferReview.Payload, true,
                interruptAt != CheckpointInterruption.None && !usePreflightInterruption ? interruption : leased);
            Assert.AreEqual(interruptAt == CheckpointInterruption.None || usePreflightInterruption ? 1 : 0, leased.Preflights);
            Assert.AreEqual(changeOwnerGeneration ? 1 : 0, ownerChanges);
            if (nonthrowingOwnerChange)
            {
                // Let the real before-replace / ReadCommittedAuthority owner fences reject the old generation.
                Assert.AreEqual("session-owner-lease-changed", transferred.Failure?.Code);
                Assert.IsNull(transferred.Payload, "A stale owner must never settle or acknowledge the transfer.");
                Assert.AreEqual(interruptAt == CheckpointInterruption.AfterCommit ? 1 : 0, leased.CommittedAuthorityReads);
            }
            if (changeOwnerGeneration && interruptAt == CheckpointInterruption.None)
            {
                Assert.AreEqual("session-owner-lease-changed", transferred.Failure?.Code);
                Assert.IsNull(transferred.Payload);
                Assert.HasCount(0, journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadConditionTransfers()));
                Assert.AreEqual(originJson, JsonSerializer.Serialize(
                    journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadOrigin())));
                Assert.AreEqual(operationsJson, JsonSerializer.Serialize(
                    journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadOperations())));
                CollectionAssert.AreEqual(canonicalBeforeReload, File.ReadAllBytes(recordPath));
                Assert.AreEqual(0, intentFault.Hits);
                Assert.AreEqual(0, interruption.CommitCount);
                var currentStamp = owners.Capture();
                Assert.IsTrue(owners.TryAcquire(currentStamp, out var currentLease));
                using (currentLease)
                {
                    var currentStore = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
                    var currentResolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(),
                        new ReadbackProfiles1601(), fixture.Resolver, new WorkspaceSessionPlaySource(currentStore, fixture.Resolver));
                    var currentPlay = new DurableSessionPlayService(new FileSessionLedgerStore(fixture.Directory), currentResolver)
                        .WithOwnerLease(owners, currentStamp, currentLease!);
                    var currentCanonical = new LeasedCheckpointProbe(new WorkspaceSessionConditionTransferStore(
                        currentStore, currentResolver, owners, currentStamp, currentLease!));
                    var staleReview = currentPlay.TransferCondition(currentStamp.Owner, saved.Id.Value,
                        transferReview.Payload, true, currentCanonical);
                    Assert.AreEqual("condition-transfer-canonical-review-stale", staleReview.Failure?.Code);
                    Assert.IsNull(staleReview.Payload);
                    Assert.AreEqual(1, currentCanonical.Preflights);
                    Assert.AreEqual(0, currentCanonical.LookupCount);
                    Assert.HasCount(0, journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadConditionTransfers()));
                    CollectionAssert.AreEqual(canonicalBeforeReload, File.ReadAllBytes(recordPath));
                }
                return;
            }
            if (changeOwnerGeneration)
            {
                var staleRecovery = play.RecoverConditionTransfer(stamp.Owner, saved.Id.Value,
                    transferReview.Payload.OperationId, leased);
                Assert.AreEqual("session-owner-lease-changed", staleRecovery.Failure?.Code);
                Assert.IsNull(staleRecovery.Payload);
                Assert.AreEqual(0, leased.LookupCount, "A stale owner must be refused before original lookup.");
                Assert.AreEqual(1, leased.Preflights);
            }
            // Reopening never borrows the old lease, even when the owner did not change.
            initialLease!.Dispose();
            stamp = owners.Capture();
            Assert.IsTrue(owners.TryAcquire(stamp, out var reopenedLease));
            using var recoveryLease = reopenedLease!;
            Assert.AreEqual(stamp, recoveryLease.Stamp);
            lease = recoveryLease;
            if (interruptAt != CheckpointInterruption.None)
            {
                string operationId = transferReview.Payload.OperationId;
                Assert.AreEqual(usePreflightInterruption ? 0 : 1, interruption.CommitCount);
                Assert.AreEqual(usePreflightInterruption && interruptAt == CheckpointInterruption.AfterIntent ? 1 : 0,
                    intentFault.Hits);
                Assert.AreEqual(nonthrowingOwnerChange ? "session-owner-lease-changed" : "journal-io-recover-original-operation",
                    transferred.Failure?.Code);
                Assert.IsNull(transferred.Payload);
                var pendingTransfers = journal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadConditionTransfers());
                Assert.HasCount(1, pendingTransfers);
                Assert.AreEqual(transferReview.Payload.Digest, pendingTransfers.Single().Intent.Review.Digest);
                Assert.IsNull(pendingTransfers.Single().Receipt, "Interruption must precede the journal receipt.");
                var published = File.ReadAllBytes(recordPath);
                if (interruptAt == CheckpointInterruption.AfterIntent)
                    CollectionAssert.AreEqual(canonicalBeforeReload, published);
                else
                    Assert.IsFalse(canonicalBeforeReload.SequenceEqual(published));

                var recoveryStore = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
                var recoveryResolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(),
                    new ReadbackProfiles1601(), fixture.Resolver, new WorkspaceSessionPlaySource(recoveryStore, fixture.Resolver));
                var recoveryJournal = new FileSessionLedgerStore(fixture.Directory);
                var recovery = new DurableSessionPlayService(recoveryJournal, recoveryResolver).WithOwnerLease(owners, stamp, lease!);
                var lookup = new CheckpointStoreProbe(
                    new WorkspaceSessionConditionTransferStore(recoveryStore, recoveryResolver, owners, stamp, lease!),
                    allowFirstCommit: false);
                var leasedLookup = new LeasedCheckpointProbe(
                    new WorkspaceSessionConditionTransferStore(recoveryStore, recoveryResolver, owners, stamp, lease!),
                    allowFirstCommit: false);
                ISessionConditionTransferStore recoveryCanonical = usePreflightInterruption ? leasedLookup : lookup;
                var unresolved = recovery.InspectConditionTransfer(stamp.Owner, saved.Id.Value, operationId);
                Assert.AreEqual("condition-transfer-requires-original-recovery", unresolved.Failure?.Code);
                Assert.AreEqual(operationId, unresolved.Failure?.OperationId);
                Assert.IsNull(unresolved.Payload);
                var inspectStore = new WorkspaceSessionConditionTransferStore(recoveryStore, recoveryResolver, owners, stamp, lease!);
                var publishedButUnacknowledged = recovery.InspectUnpublishedConditionTransfer(
                    stamp.Owner, saved.Id.Value, transferReview.Payload, inspectStore);
                Assert.IsNull(publishedButUnacknowledged.Payload);
                Assert.IsNotNull(publishedButUnacknowledged.Failure);
                transferred = recovery.RecoverConditionTransfer(stamp.Owner, saved.Id.Value, operationId, recoveryCanonical);
                Assert.AreEqual(usePreflightInterruption ? 0 : 1, lookup.LookupCount);
                Assert.AreEqual(usePreflightInterruption ? 1 : 0, leasedLookup.LookupCount);
                Assert.AreEqual(0, lookup.CommitCount);
                Assert.AreEqual(0, leasedLookup.Preflights);
                CollectionAssert.AreEqual(published, File.ReadAllBytes(recordPath));
                var acknowledged = recoveryJournal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadConditionTransfers().Single());
                Assert.AreEqual(transferReview.Payload.Digest, acknowledged.Intent.Review.Digest);
                var recoveredAgain = recovery.RecoverConditionTransfer(stamp.Owner, saved.Id.Value, operationId, recoveryCanonical);
                var submittedAgain = recovery.TransferCondition(stamp.Owner, saved.Id.Value, transferReview.Payload, true, recoveryCanonical);
                foreach (var repeatedTransfer in new[] { recoveredAgain, submittedAgain })
                {
                    Assert.AreEqual(transferred.Failure?.Code, repeatedTransfer.Failure?.Code);
                    Assert.AreEqual(transferred.Failure?.OperationId, repeatedTransfer.Failure?.OperationId);
                    Assert.AreEqual(JsonSerializer.Serialize(transferred.Payload), JsonSerializer.Serialize(repeatedTransfer.Payload));
                }
                int expectedLookups = interruptAt == CheckpointInterruption.AfterIntent ? 3 : 1;
                Assert.AreEqual(usePreflightInterruption ? 0 : expectedLookups, lookup.LookupCount);
                Assert.AreEqual(usePreflightInterruption ? expectedLookups : 0, leasedLookup.LookupCount);
                Assert.AreEqual(0, lookup.CommitCount);
                Assert.AreEqual(0, leasedLookup.Preflights);
                CollectionAssert.AreEqual(published, File.ReadAllBytes(recordPath));
                Assert.AreEqual(JsonSerializer.Serialize(pendingTransfers.Single().Intent), JsonSerializer.Serialize(acknowledged.Intent));
                Assert.HasCount(1, recoveryJournal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadConditionTransfers()));
                Assert.AreEqual(originJson, JsonSerializer.Serialize(
                    recoveryJournal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadOrigin())));
                Assert.AreEqual(operationsJson, JsonSerializer.Serialize(
                    recoveryJournal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadOperations())));
                if (interruptAt == CheckpointInterruption.AfterIntent)
                {
                    Assert.IsNull(acknowledged.Receipt);
                    Assert.IsNull(transferred.Payload);
                    Assert.AreEqual("journal-io-recover-original-operation", transferred.Failure?.Code);
                    var stillPending = recovery.InspectConditionTransfer(stamp.Owner, saved.Id.Value, operationId);
                    Assert.AreEqual("condition-transfer-requires-original-recovery", stillPending.Failure?.Code);
                    Assert.AreEqual(operationId, stillPending.Failure?.OperationId);
                    Assert.IsNull(stillPending.Payload);
                    CollectionAssert.AreEqual(canonicalBeforeReload, File.ReadAllBytes(recordPath));
                    return;
                }
                Assert.IsNotNull(acknowledged.Receipt);
                Assert.AreEqual(acknowledged.Receipt.Canonical.Digest, transferred.Payload?.Canonical.Digest);
            }
            Assert.IsNull(transferred.Failure, transferred.Failure?.Code);
            Assert.IsNotNull(transferred.Payload);
            var receipt = transferred.Payload.Canonical;
            Assert.AreEqual(transferReview.Payload.OperationId, receipt.Intent.Review.OperationId);
            Assert.AreEqual(transferReview.Payload.Digest, receipt.Intent.Review.Digest);
            Assert.AreEqual(saved.ContentRevision + 1, receipt.RecordedRevision);
            Assert.AreEqual(64, receipt.Digest.Length);
            Assert.AreEqual(64, receipt.PostimageDigest.Length);
            AssertManualAmmo(transferred.Payload.ContinuedAuthority.Ammunition, 6);

            // Fresh canonical projection reads the saved clip; no reload or transfer is dispatched again.
            var reopened = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
            var after = reopened.WithCurrentRuleEnvironment(owners, stamp, saved.Id, (observed, _) => observed);
            Assert.AreEqual(saved.ContentRevision + 1, after.ContentRevision);
            Assert.AreEqual(after.ContentRevision, after.SavedRevision);
            Assert.AreEqual("sr5", after.Document.RulesetId);
            Assert.AreEqual(saved.ContentRevision, enrolled.LocalHistory.ImportedThroughRevision);
            Assert.AreEqual(enrolled.LocalHistory.ImportedThroughRevision, after.LocalHistory!.ImportedThroughRevision);
            Assert.AreEqual(enrolled.LocalHistory.ImportedSnapshotDigest, after.LocalHistory.ImportedSnapshotDigest);
            Assert.AreEqual(enrolled.LocalHistory.IncarnationId, after.LocalHistory.IncarnationId);
            Assert.AreEqual(JsonSerializer.Serialize(enrolled.LocalHistory.LastRestore),
                JsonSerializer.Serialize(after.LocalHistory.LastRestore));
            Assert.HasCount(1, after.Document.AuxiliaryState.SessionConditionTransfers!);
            Assert.AreEqual(JsonSerializer.Serialize(receipt),
                JsonSerializer.Serialize(after.Document.AuxiliaryState.SessionConditionTransfers!.Single()));
            Assert.IsNotNull(after.Document.AuxiliaryState.SessionPlaySettlement5712);
            var settlement = after.Document.AuxiliaryState.SessionPlaySettlement5712;
            Assert.IsNull(enrolled.Document.AuxiliaryState.SessionPlaySettlement5712);
            var first = SessionConditionTransferRules.Apply(enrolled, receipt.Intent, settlement);
            // Apply computes the postimage before the store captures the new rule environment.
            // Compare the same receipt stage, then verify the store-bound digest as well.
            Assert.AreEqual(string.Empty, first.Receipt.EnvironmentDigest);
            Assert.AreEqual(64, receipt.EnvironmentDigest.Length);
            Assert.AreEqual(receipt.PostimageDigest, first.Receipt.PostimageDigest);
            var unbound = receipt with { EnvironmentDigest = string.Empty, Digest = string.Empty };
            Assert.AreEqual(SessionPlayEncoding.Digest(unbound), first.Receipt.Digest);
            var bound = first.Receipt with { EnvironmentDigest = receipt.EnvironmentDigest, Digest = string.Empty };
            Assert.AreEqual(receipt.Digest, SessionPlayEncoding.Digest(bound));
            Assert.AreEqual(after.Document.Content, first.Document.Content);
            Assert.AreSame(settlement, first.Document.AuxiliaryState.SessionPlaySettlement5712);
            var invalid = Assert.ThrowsExactly<SessionPlayException>(() =>
                SessionConditionTransferRules.Apply(enrolled, receipt.Intent, settlement with { Digest = "" }));
            Assert.AreEqual("ammunition-continuation-invalid", invalid.Failure.Code);
            Assert.AreEqual(originJson, JsonSerializer.Serialize(after.Document.AuxiliaryState.SessionPlaySettlement5712.Origin));
            Assert.AreEqual(operationsJson, JsonSerializer.Serialize(after.Document.AuxiliaryState.SessionPlaySettlement5712.Operations));
            Assert.AreEqual(JsonSerializer.Serialize(saved.Document.AuxiliaryState),
                JsonSerializer.Serialize(after.Document.AuxiliaryState with
                {
                    SessionCondition = saved.Document.AuxiliaryState.SessionCondition,
                    SessionConditionTransfers = saved.Document.AuxiliaryState.SessionConditionTransfers,
                    SessionPlaySettlement5712 = saved.Document.AuxiliaryState.SessionPlaySettlement5712
                }), "Creation, purchases and all other auxiliary history must survive unchanged.");
            string expectedClip = "<clips><clip><id>" + gearId.ToString("D")
                + "</id><count>6</count></clip></clips>";
            Assert.AreEqual(saved.Document.Content.Replace("</weapon>", expectedClip + "</weapon>", StringComparison.Ordinal),
                after.Document.Content, "Only the new clip may change the saved XML, including source IDs and stock quantity.");
            byte[] canonicalAfterTransfer = File.ReadAllBytes(recordPath);

            var freshJournal = new FileSessionLedgerStore(fixture.Directory);
            var freshSource = new WorkspaceSessionPlaySource(reopened, fixture.Resolver);
            var freshResolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(),
                new ReadbackProfiles1601(), fixture.Resolver, freshSource);
            var freshCanonical = new WorkspaceSessionConditionTransferStore(reopened, freshResolver, owners, stamp, lease!);
            var persisted = freshCanonical.Read(stamp.Owner, saved.Id.Value);
            Assert.AreEqual(after.SavedRevision, persisted.ContentRevision);
            Assert.AreEqual(after.SavedRevision, persisted.SavedRevision);
            AssertManualAmmo(persisted.Authority.Ammunition, 6);
            var freshPlay = new DurableSessionPlayService(freshJournal, freshResolver).WithOwnerLease(owners, stamp, lease!);
            var freshProjection = freshPlay.GetCharacterProjection(stamp.Owner, saved.Id.Value);
            Assert.IsNull(freshProjection.Failure, freshProjection.Failure?.Code);
            Assert.IsNotNull(freshProjection.Payload);
            AssertManualAmmo(freshProjection.Payload.Overlay.Play!.Ammunition, 6);
            Assert.AreEqual(feed.Id, freshProjection.Payload.Overlay.Play.Ammunition!.Weapons.Single().Feed);
            var freshFire = freshProjection.Payload.Overlay.Play.Weapons.Single();
            Assert.AreEqual(weaponId, freshFire.Identity.WeaponId);
            Assert.AreEqual(gearId, freshFire.Identity.AmmoGearId);
            Assert.AreEqual(6, freshFire.AmmoRemaining);
            Assert.AreEqual(10m, freshFire.AmmoGearQuantity);
            Assert.HasCount(1, freshProjection.Payload.Overlay.Play.History);
            Assert.AreEqual(reload.Events.Single().EventId, freshProjection.Payload.Overlay.Play.History.Single().EventId);
            var inspected = freshPlay.InspectConditionTransfer(stamp.Owner, saved.Id.Value, transferReview.Payload.OperationId);
            Assert.IsNull(inspected.Failure, inspected.Failure?.Code);
            Assert.IsNotNull(inspected.Payload);
            Assert.AreEqual(JsonSerializer.Serialize(transferred.Payload), JsonSerializer.Serialize(inspected.Payload));

            // Reuse the real saved fixture for a detached negative: a nonempty clip may not name the weapon as gear.
            freshSource.ReadCurrent5699(owners, stamp, lease!, saved.Id.Value, (observed, _, _, _) =>
            {
                var capture = NativeSessionPlayInitialization.Capture(
                    observed, fixture.Resolver, Chummer5aLegacyImportCompatibility.ProfileV2);
                var current = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(observed, capture, fixture.Queries);
                Assert.IsNotNull(current);
                // Prove the consumer boundary on the same freshly reopened runner.
                // A successfully verified weapon must not unlock an unrelated focus.
                var ownersForStock = CharacterSheetDerivedQuery.ResolveCurrentNativeOwners7846(current, fixture.Resolver);
                Assert.IsNotNull(ownersForStock);
                var stockGraph = XElement.Parse(observed.Document.Content, LoadOptions.PreserveWhitespace);
                stockGraph.Elements("improvements").Remove();
                stockGraph.Add(new XElement("improvements", ownersForStock.Effects.Select(row => new XElement(row))));
                Assert.IsTrue(ownersForStock.MatchesCurrentWeaponLoadout5696(stockGraph));
                Assert.AreEqual(buildMethod == CharacterCreationBuildMethods.Priority,
                    ownersForStock.MatchesCurrentStockLoadout5696(stockGraph));
                if (buildMethod == CharacterCreationBuildMethods.SumToTen)
                    Assert.IsFalse(ownersForStock.HasNativeStockObservation8048);
                // A successful match must not authorize a caller's changed calculation.
                var cleanStockGraph = new XElement(stockGraph);
                stockGraph.Element("weapons")!.Elements("weapon").Single()
                    .Element("clips")!.Elements("clip").Single().Element("count")!.Value = "7";
                Assert.IsFalse(ownersForStock.MatchesCurrentWeaponLoadout5696(stockGraph));
                Assert.IsFalse(ownersForStock.MatchesCurrentStockLoadout5696(stockGraph));
                Assert.IsTrue(ownersForStock.MatchesCurrentWeaponLoadout5696(cleanStockGraph));
                Assert.AreEqual(buildMethod == CharacterCreationBuildMethods.Priority,
                    ownersForStock.MatchesCurrentStockLoadout5696(cleanStockGraph));
                if (buildMethod == CharacterCreationBuildMethods.SumToTen)
                    Assert.IsFalse(ownersForStock.HasNativeStockObservation8048);
                var invalidCharacter = XElement.Parse(observed.Document.Content);
                var clip = invalidCharacter.Element("weapons")!.Elements("weapon").Single()
                    .Element("clips")!.Elements("clip").Single();
                Assert.AreEqual("6", clip.Element("count")!.Value);
                Assert.AreEqual(gearId.ToString("D"), clip.Element("id")!.Value);
                Assert.IsFalse(invalidCharacter.Descendants("gear").Any(row =>
                    row.Element("guid")?.Value == weaponId.ToString("D")));
                clip.Element("id")!.Value = weaponId.ToString("D");
                string invalidXml = invalidCharacter.ToString(SaveOptions.DisableFormatting);
                var invalid = observed with
                {
                    Document = observed.Document with { State = observed.Document.State with { Payload = invalidXml } }
                };
                var invalidCapture = current.Capture.RecaptureCurrentEnvironment(invalidXml,
                    current.SemanticsProfile, current.SemanticsFingerprint);
                Assert.IsNotNull(invalidCapture);
                Assert.AreEqual(current.RequiredPackageSetDigest, invalidCapture.RequiredPackageSetDigest);
                var candidate = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(invalid, invalidCapture, fixture.Queries);
                Assert.IsNotNull(candidate);
                Assert.AreEqual(current.SemanticsProfile, candidate.SemanticsProfile);
                Assert.AreEqual(current.SemanticsFingerprint, candidate.SemanticsFingerprint);
                var rejected = CharacterCurrentRuleEnvironmentAdmission.AdmitCurrentEnvironment(invalid, invalidCapture, fixture.Queries);
                Assert.IsNull(rejected.Execution, "A nonempty clip must resolve to compatible saved ammunition gear.");
                Assert.IsTrue(rejected.Blockers.Count > 0);
                Assert.IsTrue(current.IsUnchanged);
                AssertNativeManualAmmunitionRequiresProof(observed, capture, fixture.Queries);
                return persisted.Authority;
            });
            CollectionAssert.AreEqual(canonicalAfterTransfer, File.ReadAllBytes(recordPath));
            Assert.AreEqual(originJson, JsonSerializer.Serialize(
                freshJournal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadOrigin())));
            Assert.AreEqual(operationsJson, JsonSerializer.Serialize(
                freshJournal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadOperations())));
            var transfers = freshJournal.Inspect(stamp.Owner, saved.Id.Value, reader => reader!.ReadConditionTransfers());
            Assert.HasCount(1, transfers);
            Assert.IsNotNull(transfers.Single().Receipt);
            Assert.AreEqual(JsonSerializer.Serialize(transferred.Payload), JsonSerializer.Serialize(transfers.Single().Receipt));

            if (verifySecondTransfer)
            {
                // Checkpointing updates the base version but does not reset
                // the session sequence or remove its last committed event.
                var previousEvent = reload.Events.Single();
                var secondFrame = freshProjection.Payload.Overlay;
                var secondReload = new SessionPatchRequest(secondFrame.OverlayId, secondFrame.BaseCharacterVersion,
                    [new("native-manual-ammo-second-event", secondFrame.OverlayId, secondFrame.BaseCharacterVersion,
                        "native-manual-ammo-second-device", stamp.Owner.NormalizedValue,
                        previousEvent.Sequence + 1L, SessionPlayEventTypes.WeaponReload,
                        new Dictionary<string, RulesetCapabilityValue>
                        {
                            ["weaponId"] = new("string", StringValue: weaponId.ToString("D")),
                            ["gearId"] = new("string", StringValue: gearId.ToString("D")),
                            ["feed"] = new("string", StringValue: feed.Id),
                            ["rounds"] = new("integer", IntegerValue: 2),
                            ["kind"] = new("string", StringValue: nameof(SessionPlayAmmoTransferKind.Reload)),
                            ["revision"] = new("string", StringValue: freshFire.Revision),
                            ["ammoRevision"] = new("string", StringValue: secondFrame.Play!.Ammunition!.Revision)
                        }, new DateTimeOffset(2080, 1, 1, 0, 1, 0, TimeSpan.Zero),
                        ParentEventId: previousEvent.EventId)])
                { OperationId = "native-manual-ammo-second-reload" };
                var secondPreview = freshPlay.PreviewCharacterAmmunition5701(stamp.Owner, saved.Id.Value, secondReload);
                Assert.IsNull(secondPreview.Failure, secondPreview.Failure?.Code);
                Assert.IsNotNull(secondPreview.Payload);
                AssertManualAmmo(secondPreview.Payload.Before, 6);
                AssertManualAmmo(secondPreview.Payload.After, 8);
                var secondConfirmed = freshPlay.ConfirmCharacterAmmunition5701(
                    stamp.Owner, saved.Id.Value, secondPreview.Payload, true);
                Assert.IsNull(secondConfirmed.Failure, secondConfirmed.Failure?.Code);
                Assert.IsNotNull(secondConfirmed.Payload);
                AssertManualAmmo(secondConfirmed.Payload.Play!.Ammunition, 8);
                var secondReview = freshPlay.ReviewConditionTransfer(stamp.Owner, saved.Id.Value,
                    "native-manual-ammo-second-transfer", freshCanonical);
                Assert.IsNull(secondReview.Failure, secondReview.Failure?.Code);
                Assert.IsNotNull(secondReview.Payload);
                CollectionAssert.AreEqual(canonicalAfterTransfer, File.ReadAllBytes(recordPath));

                string changedPath = recordPath;
                if (drift == "current-source")
                {
                    using var record = JsonDocument.Parse(canonicalAfterTransfer);
                    string digest = record.RootElement.GetProperty("RetainedRuleSources")
                        .GetProperty("CurrentEnvironment").GetProperty("CaptureDigest").GetString()!;
                    changedPath = Directory.EnumerateFiles(fixture.Directory, digest[7..] + ".bin",
                        SearchOption.AllDirectories).Single(path =>
                            Path.GetFileName(Path.GetDirectoryName(path)) == persisted.IncarnationId);
                }
                byte[] originalBytes = File.ReadAllBytes(changedPath);
                DateTime originalTime = File.GetLastWriteTimeUtc(changedPath);
                int mutations = 0, afterReadmission = 0;
                CharacterCreationEffectivePolicyTests.ConditionTransferLoanEvaluations? evaluations = null;
                using (evaluations = new(afterEvaluation: () =>
                {
                    // AFTER readmission is followed by the initial fresh BEFORE/
                    // AFTER fence. Mutate as that last evaluation returns, after
                    // the write admission has bound the original record bytes.
                    if (drift is null || evaluations!.ReadmissionCount != 1 || mutations != 0
                        || ++afterReadmission != 3) return;
                    byte[] changed = drift == "record" ? [.. originalBytes, (byte)' '] : originalBytes.ToArray();
                    if (drift == "current-source") changed[^1] ^= 1;
                    File.WriteAllBytes(changedPath, changed);
                    File.SetLastWriteTimeUtc(changedPath, originalTime);
                    ++mutations;
                }, countReadmission: true))
                {
                    var secondTransfer = freshPlay.TransferCondition(stamp.Owner, saved.Id.Value,
                        secondReview.Payload, true, freshCanonical);
                    Assert.AreEqual(buildMethod == CharacterCreationBuildMethods.Priority ? 1 : 2,
                        evaluations.ReadmissionCount,
                        "Priority reauthenticates frozen BEFORE and evaluates AFTER once; Sum-to-Ten retains both evaluations.");
                    if (drift is not null)
                    {
                        Assert.AreEqual(1, mutations);
                        Assert.IsNotNull(secondTransfer.Failure);
                        Assert.IsNull(secondTransfer.Payload);
                        byte[] expectedRecord = drift == "record"
                            ? [.. canonicalAfterTransfer, (byte)' '] : canonicalAfterTransfer;
                        CollectionAssert.AreEqual(expectedRecord, File.ReadAllBytes(recordPath),
                            "A failed transfer must not replace the canonical record or append a receipt.");
                        Assert.AreEqual(originalTime, File.GetLastWriteTimeUtc(changedPath));
                        if (drift == "current-source")
                            Assert.AreEqual(originalBytes.LongLength, new FileInfo(changedPath).Length);
                        return;
                    }
                    Assert.IsNull(secondTransfer.Failure, secondTransfer.Failure?.Code);
                    Assert.IsNotNull(secondTransfer.Payload);
                    AssertManualAmmo(secondTransfer.Payload.ContinuedAuthority.Ammunition, 8);
                    Assert.AreEqual(receipt.RecordedRevision + 1, secondTransfer.Payload.Canonical.RecordedRevision);
                }
                var finalStore = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
                var finalSource = new WorkspaceSessionPlaySource(finalStore, fixture.Resolver);
                var finalResolver = new WorkspaceSessionPlayAuthorityResolver(null!, new ReadbackRuntime1601(),
                    new ReadbackProfiles1601(), fixture.Resolver, finalSource);
                var finalCanonical = new WorkspaceSessionConditionTransferStore(finalStore, finalResolver, owners, stamp, lease!);
                var finalBinding = finalCanonical.Read(stamp.Owner, saved.Id.Value);
                Assert.AreEqual(receipt.RecordedRevision + 1, finalBinding.ContentRevision);
                Assert.AreEqual(finalBinding.ContentRevision, finalBinding.SavedRevision);
                AssertManualAmmo(finalBinding.Authority.Ammunition, 8);
                var finalSaved = finalStore.WithCurrentRuleEnvironment(owners, stamp, saved.Id, (observed, _) => observed);
                Assert.HasCount(2, finalSaved.Document.AuxiliaryState.SessionConditionTransfers!);
                Assert.AreEqual(JsonSerializer.Serialize(receipt), JsonSerializer.Serialize(
                    finalSaved.Document.AuxiliaryState.SessionConditionTransfers![0]));
                var finalClip = XElement.Parse(finalSaved.Document.Content).Element("weapons")!
                    .Elements("weapon").Single().Element("clips")!.Elements("clip").Single();
                Assert.AreEqual("8", finalClip.Element("count")!.Value);
                Assert.AreEqual(gearId.ToString("D"), finalClip.Element("id")!.Value);
            }
        }

        void AssertManualAmmo(SessionPlayAmmunition? actual, int loadedRounds)
        {
            Assert.IsNotNull(actual);
            Assert.HasCount(1, actual.Inventory);
            Assert.HasCount(1, actual.Weapons);
            var stock = actual.Inventory.Single();
            Assert.AreEqual(gearId, stock.GearId);
            Assert.AreEqual(ammunitionSource, stock.SourceId);
            Assert.AreEqual(10, stock.TotalRounds);
            Assert.AreEqual(10 - loadedRounds, stock.AvailableRounds);
            var weapon = actual.Weapons.Single();
            Assert.AreEqual(weaponId, weapon.WeaponId);
            Assert.AreEqual(1, weapon.AmmoSlot);
            CollectionAssert.AreEqual(new[] { gearId }, weapon.CompatibleGearIds.ToArray());
            Assert.AreEqual(loadedRounds, weapon.LoadedRounds);
            Assert.AreEqual(loadedRounds == 0 ? Guid.Empty : gearId, weapon.LoadedGearId);
            Assert.AreEqual(stock.TotalRounds, stock.AvailableRounds + weapon.LoadedRounds);
        }
    }

    private static void AssertNativeManualAmmunitionRequiresProof(WorkspaceStoredDocument observed,
        CharacterCreationRuleSourceCapture capture, ICharacterFileQueries queries)
    {
        // Start from the reopened, loaded canonical runner. Keep its exact XML
        // and retained source closure while independently removing native proof.
        var admitted = CharacterCurrentRuleEnvironmentAdmission.AdmitCurrentEnvironment(observed, capture, queries);
        Assert.IsNotNull(admitted.Execution, string.Join(",", admitted.Blockers));
        var auxiliary = observed.Document.AuxiliaryState;
        var archive = auxiliary.CharacterCreationFinalizationArchive;
        Assert.IsNotNull(archive);
        Assert.IsNotNull(archive.State.CharacterCreationPrerequisiteDraft);
        Assert.HasCount(1, auxiliary.CharacterCreationFinalizationReceipts!);
        foreach (var (proof, missing) in new[]
        {
            ("finalization archive", auxiliary with { CharacterCreationFinalizationArchive = null }),
            ("finalization receipt", auxiliary with { CharacterCreationFinalizationReceipts = null }),
            ("native history", auxiliary with
            {
                CharacterCreationFinalizationArchive = null,
                CharacterCreationFinalizationReceipts = null
            }),
            ("untampered ranked grant archive", auxiliary with
            {
                CharacterCreationFinalizationArchive = archive with
                {
                    State = archive.State with { CharacterCreationPrerequisiteDraft = null }
                }
            })
        })
        {
            var invalid = observed with
            {
                Document = observed.Document with
                {
                    State = observed.Document.State with { AuxiliaryState = missing }
                }
            };
            Assert.AreEqual(observed.Document.Content, invalid.Document.Content);
            Assert.IsTrue(capture.MatchesOriginalCharacter(invalid.Document.Content));
            var rejected = CharacterCurrentRuleEnvironmentAdmission.AdmitCurrentEnvironment(invalid, capture, queries);
            Assert.IsNull(rejected.Execution, "Loaded native ammunition requires its " + proof + ".");
            Assert.IsTrue(rejected.Blockers.Count > 0);
        }

        // Recapture the changed method through the real readmission boundary;
        // a stale character/capture mismatch would not test unknown-method refusal.
        var unknownCharacter = XElement.Parse(observed.Document.Content);
        unknownCharacter.Element("buildmethod")!.Value = "UnknownNativeMethod";
        var unknown = observed with
        {
            Document = observed.Document with
            {
                State = observed.Document.State with
                {
                    Payload = unknownCharacter.ToString(SaveOptions.DisableFormatting)
                }
            }
        };
        var unknownAdmission = admitted.Execution.ReadmitProposedCurrentEnvironment(observed, capture, queries, unknown);
        Assert.IsNull(unknownAdmission.AfterExecution, "An unknown method must not inherit ranked ammunition authority.");
        Assert.IsTrue(unknownAdmission.Blockers.Count > 0);
        CollectionAssert.DoesNotContain(unknownAdmission.Blockers.ToArray(), "current-rule-environment-before-binding-changed");
        CollectionAssert.DoesNotContain(unknownAdmission.Blockers.ToArray(), "current-rule-environment-character-mismatch");
        CollectionAssert.DoesNotContain(unknownAdmission.Blockers.ToArray(), "current-rule-environment-after-observation-unavailable");
        CollectionAssert.DoesNotContain(unknownAdmission.Blockers.ToArray(), "current-rule-environment-after-retained-capture-unavailable");
        CollectionAssert.DoesNotContain(unknownAdmission.Blockers.ToArray(), "current-rule-environment-after-binding-changed");
    }

    private sealed class NoAmbientManualWeapons : IRulesetWorkspaceCodecResolver
    {
        internal int Attempts { get; private set; }
        public IRulesetWorkspaceCodec Resolve(string? rulesetId)
        {
            Attempts++;
            throw new InvalidOperationException("The enrolled runner requires retained source authority.");
        }
    }
}
