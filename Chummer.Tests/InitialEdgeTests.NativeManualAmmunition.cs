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
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
    private static (FileWorkspaceStore Store, WorkspaceStoredDocument Saved, Guid AmmunitionSource)
        CreateManualPistol(CharacterCreationFinalizationServiceTests.ReadyContext fixture, bool buyAmmunition)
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
        Assert.AreEqual(CharacterCreationBuildMethods.Priority, character.Element("buildmethod")!.Value);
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
    [DataRow(false)]
    [DataRow(true)]
    public void First_play_admits_native_manual_light_pistol_with_optional_before_run_ammunition(bool buyAmmunition)
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(
            includeGearReview: true, includeNonEmptyPurchases: false,
            buildMethod: CharacterCreationBuildMethods.Priority);
        var (store, saved, _) = CreateManualPistol(fixture, buyAmmunition);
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
    public void Native_manual_purchased_ammunition_reload_settles_once_and_reopens_without_dispatch()
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(
            includeGearReview: true, includeNonEmptyPurchases: false,
            buildMethod: CharacterCreationBuildMethods.Priority);
        var (store, saved, ammunitionSource) = CreateManualPistol(fixture, buyAmmunition: true);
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
        using (lease)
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
            CollectionAssert.AreEqual(canonicalBeforeReload, File.ReadAllBytes(recordPath),
                "A confirmed local reload must leave the canonical save untouched until transfer.");

            var canonical = new WorkspaceSessionConditionTransferStore(store, resolver, owners, stamp, lease!);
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
            var transferred = play.TransferCondition(stamp.Owner, saved.Id.Value, transferReview.Payload, true, canonical);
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
