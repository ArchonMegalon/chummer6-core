using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
    [TestMethod]
    public void Native_manual_priority_B_magician_keeps_confirmed_grants_in_loaded_drone_attack_readback()
    {
        // Ordinary native bootstrap, manual confirmations and finalization issue
        // the history. No imported character or reconstructed grant receipt does.
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(
            includeGearReview: true, talentValue: "Magician", talentRank: "B", metatypeName: "Human",
            buildMethod: CharacterCreationBuildMethods.Priority);
        Finalize(fixture);
        var saved = fixture.Store.Get(fixture.WorkspaceId).Value!;
        var archive = saved.Document.AuxiliaryState.CharacterCreationFinalizationArchive!;
        Assert.IsNotNull(archive);
        Assert.IsNull(archive.CompletionAuthority, "This is manual finalization, not a Finish proposal.");
        Assert.HasCount(1, saved.Document.AuxiliaryState.CharacterCreationFinalizationReceipts!);
        var prerequisite = archive.State.CharacterCreationPrerequisiteDraft!;
        Assert.IsNotNull(prerequisite);
        Assert.AreEqual(saved.Id, prerequisite.WorkspaceId);
        Assert.AreEqual("Human", prerequisite.HeritageSelection!.MetatypeName);
        Assert.AreEqual("Magician", prerequisite.TalentSelection!.Value);
        Assert.AreEqual(4, prerequisite.TalentSelection.Magic);
        Assert.HasCount(2, prerequisite.TalentSelection.GrantPlan!.ActiveSkills);
        Assert.IsTrue(prerequisite.TalentSelection.GrantPlan.ActiveSkills.All(grant => grant.BaseRating == 4));

        // Reuse only the maintained stock inventory shape. Its character,
        // settings, Priority selections and history never enter this workspace.
        // This fixture represents already-owned equipment, not its purchase.
        var character = XElement.Parse(saved.Document.Content);
        var stock = XElement.Load(Path.Combine(CharacterCreationFinalizationServiceTests.ReadyContext.FindCoreRoot(),
            "Chummer.Tests", "TestData", "DroneAttack", "StockLoaded.chum5"));
        foreach (string section in new[] { "gears", "vehicles" })
        {
            Assert.IsFalse(character.Elements(section).Elements().Any());
            character.SetElementValue(section, null);
            character.Add(new XElement(stock.Element(section)!));
        }
        string history = JsonSerializer.Serialize(saved.Document.AuxiliaryState);
        string incarnation = saved.LocalHistory!.IncarnationId;
        var replacement = saved.Document with
        {
            State = saved.Document.State with { Payload = character.ToString(SaveOptions.DisableFormatting) }
        };
        var write = fixture.Store.ReplaceWorkspaceDocumentAndCheckpoint(
            saved.Id, saved.ContentRevision, replacement);
        Assert.IsTrue(write.Success, write.Error);

        // Reopen the same identity through the real store before obtaining any
        // source capability. The generic edit must preserve the native archive.
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
        saved = store.Get(fixture.WorkspaceId).Value!;
        Assert.AreEqual(history, JsonSerializer.Serialize(saved.Document.AuxiliaryState));
        Assert.AreEqual(incarnation, saved.LocalHistory!.IncarnationId);
        Assert.AreEqual(0L, saved.LocalHistory.ImportedThroughRevision);
        Assert.IsNull(saved.LocalHistory.LastRestore);
        Assert.AreEqual(saved.ContentRevision, saved.SavedRevision);
        Assert.AreEqual("sr5", saved.Document.RulesetId);
        character = XElement.Parse(saved.Document.Content);
        Assert.AreEqual("SR5", character.Element("gameedition")!.Value);
        Assert.AreEqual("True", character.Element("created")!.Value);
        Assert.AreEqual("B,3", character.Element("priorityspecial")!.Value);
        Assert.HasCount(7, character.Element("spells")!.Elements("spell").ToArray());
        var drone = character.Element("vehicles")!.Elements("vehicle").Single();
        var weapon = drone.Element("weaponmounts")!.Elements("weaponmount").Single()
            .Element("weapons")!.Elements("weapon").Single();
        var program = drone.Element("gears")!.Elements("gear")
            .Single(gear => gear.Element("name")?.Value == "[Weapon] Targeting Autosoft");
        Guid weaponId = Guid.Parse(weapon.Element("guid")!.Value);
        Assert.AreEqual("Colt America L36", weapon.Element("name")!.Value);
        Assert.AreEqual("DogBrain", weapon.Element("firingmode")!.Value);

        var context = fixture.Resolver.TryCreateContext(saved.Document.Content);
        Assert.IsNotNull(context);
        Assert.IsTrue(CharacterCreationPriorityGrantAuthority3563.TryCapture(saved, context, out var proof),
            "The native receipt must issue a real grant capability for this workspace and current sources.");
        Assert.IsNotNull(proof);
        Assert.IsTrue(proof.TryResolve(character, context, out var grants, out _, out _));
        Assert.HasCount(2, grants.Skills);
        Assert.IsTrue(grants.Skills.Values.All(grant => grant.BaseRating == 4));
        var full = CharacterSheetDerivedQuery.Parse(saved, fixture.Resolver);
        Assert.IsNull(full.UnavailableReason, full.UnavailableReason);
        Assert.AreEqual(4, full.Attributes.Single(attribute => attribute.Name == "MAG").Total);
        var diagnostics = new List<SessionPlayDiagnostic>();
        var physical = CharacterSheetDerivedQuery.ParsePlayAmmunition5701(saved, fixture.Resolver,
            diagnostics, out var weapons, out var ammunition);
        Assert.IsNull(physical.UnavailableReason, physical.UnavailableReason);
        Assert.IsNotNull(ammunition, string.Join("; ", diagnostics));
        var custody = ammunition.Weapons.Single(row => row.WeaponId == weaponId);
        Assert.AreEqual(10, custody.LoadedRounds);
        Assert.AreEqual(10, weapons.Single(row => row.Identity.WeaponId == weaponId).AmmoRemaining);
        var rounds = ammunition.Inventory.Single(row => row.GearId == custody.LoadedGearId);
        Assert.AreEqual(20, rounds.TotalRounds);
        Assert.AreEqual(10, rounds.AvailableRounds);

        // Saved SkillBase rows alone are not proof, and a damaged native archive
        // cannot be replaced by the otherwise identical XML or workspace identity.
        Assert.IsNotNull(CharacterSheetDerivedQuery.Parse(saved.Document.Content, fixture.Resolver).UnavailableReason);
        foreach (var invalidAuxiliary in new[]
        {
            saved.Document.AuxiliaryState with { CharacterCreationFinalizationReceipts = [] },
            saved.Document.AuxiliaryState with
            {
                CharacterCreationFinalizationArchive = archive with
                {
                    State = archive.State with
                    {
                        CharacterCreationPrerequisiteDraft = prerequisite with { TalentSelection = null }
                    }
                }
            }
        })
        {
            var invalid = saved with
            {
                Document = saved.Document with
                {
                    State = saved.Document.State with { AuxiliaryState = invalidAuxiliary }
                }
            };
            Assert.IsFalse(CharacterCreationPriorityGrantAuthority3563.TryCapture(invalid, context, out _));
            var rejected = CharacterSheetDerivedQuery.ParsePlayAmmunition5701(invalid, fixture.Resolver,
                [], out var deniedWeapons, out var deniedAmmunition);
            Assert.IsNotNull(rejected.UnavailableReason);
            Assert.IsEmpty(deniedWeapons);
            Assert.IsNull(deniedAmmunition);
        }

        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var stamp = owners.Capture();
        var journal = new FileSessionLedgerStore(fixture.Directory);
        var service = new WorkspaceCharacterCareerGearEquipmentService(store, fixture.Resolver, owners, journal);
        owners.Set(new OwnerScope("other-native-drone-owner"));
        owners.Set(OwnerScope.LocalSingleUser);
        Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Conflict, service.Read(stamp, saved.Id).Outcome);
        stamp = owners.Capture();
        var read = service.Read(stamp, saved.Id);
        Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Available, read.Outcome, read.Error);
        Assert.IsNotNull(read.Catalog);
        Assert.AreEqual(stamp.Owner.NormalizedValue, read.Catalog.Binding.OwnerId);
        Assert.AreEqual(saved.Id, read.Catalog.Binding.WorkspaceId);
        Assert.AreEqual(saved.ContentRevision, read.Catalog.Binding.ContentRevision);
        Assert.AreEqual(incarnation, read.Catalog.Binding.IncarnationId);
        Assert.IsNotNull(read.Catalog.Autosofts, read.Catalog.AutosoftError);

        var selection = new SessionDroneAttackSelection(Guid.Parse(drone.Element("guid")!.Value),
            weaponId, Guid.Parse(program.Element("guid")!.Value)) { Range = "short", RunLocallyAlone = true };

        void AssertLoadedAttackDenied(CharacterCareerGearEquipmentCatalog catalog, string scenario)
        {
            var denied = SessionDroneAttackLoadoutQuery.Review("sr5", catalog, selection);
            Assert.IsTrue(denied.LoadoutMatches, scenario + ": " + denied.LoadoutBlocker);
            Assert.IsNotNull(denied.Source, scenario);
            Assert.AreEqual(SessionDroneEquipmentState.Representable, denied.Source.EquipmentState, scenario);
            Assert.AreEqual(SessionDroneAttackPreviewState.Unavailable, denied.Source.PreviewState, scenario);
            Assert.AreEqual(SessionDroneAttackReadiness.Unavailable, denied.Source.Readiness, scenario);
            Assert.IsFalse(denied.CanRoll, scenario);
            Assert.IsNull(denied.DicePool, scenario);
            Assert.IsNull(denied.Source.Pilot, scenario);
            Assert.IsNull(denied.Source.Accuracy, scenario);
            Assert.IsEmpty(denied.Source.Ranges, scenario);
            StringAssert.Contains(denied.AttackBlocker!,
                "Loaded ammunition needs current owner, slot and shared-stock authority", scenario);
        }

        // A successful workspace read must not lend its native confirmation to
        // a subsequent XML-only source read. Keep the real binding and resolve
        // the actual inventory again; do not manufacture attack source rows.
        Assert.IsTrue(context.TryResolveDroneAutosoftCatalog(saved.Document.Content, out var rawAutosofts));
        Assert.IsNotNull(rawAutosofts);
        AssertLoadedAttackDenied(read.Catalog with { Autosofts = rawAutosofts }, "raw XML without authority");

        // A vehicle and weapon are present, but this firing mode never admits
        // an autonomous roll. Do not replay creation history for this catalog.
        var manualXml = XElement.Parse(saved.Document.Content);
        manualXml.Descendants("firingmode").Single().Value = "ManualOperation";
        var manual = saved with { Document = saved.Document with
        {
            State = saved.Document.State with { Payload = manualXml.ToString(SaveOptions.DisableFormatting) }
        } };
        int manualCaptures = 0;
        Assert.IsTrue(CharacterCareerGearEquipmentTransaction.TryReadForDisplay(stamp.Owner, manual,
            fixture.Resolver, read.Catalog.Binding.RuntimeDigest, out var manualCatalog,
            read.Catalog.Binding.SlotGeneration, _ => { manualCaptures++; return null; }));
        Assert.IsNotNull(manualCatalog?.Autosofts);
        Assert.AreEqual(SessionDroneAttackReadiness.UnsupportedFiringMode, manualCatalog.Autosofts.Attacks!.Single().Readiness);
        Assert.AreEqual(0, manualCaptures);

        // Exercise the same display transaction used by the store. Only the
        // native confirmation changes: XML, ownership, revision, incarnation,
        // slot and source resolver remain those of the successful read above.
        foreach (var (scenario, invalidPrerequisite) in new[]
        {
            ("absent native confirmation", (CharacterCreationPrerequisiteDraft?)null),
            ("changed native confirmation", prerequisite with
            {
                TalentSelection = prerequisite.TalentSelection with { Magic = 5 }
            })
        })
        {
            var invalid = saved with
            {
                Document = saved.Document with
                {
                    State = saved.Document.State with
                    {
                        AuxiliaryState = saved.Document.AuxiliaryState with
                        {
                            CharacterCreationFinalizationArchive = archive with
                            {
                                State = archive.State with { CharacterCreationPrerequisiteDraft = invalidPrerequisite }
                            }
                        }
                    }
                }
            };
            int captures = 0;
            Assert.IsTrue(CharacterCareerGearEquipmentTransaction.TryReadForDisplay(stamp.Owner, invalid,
                fixture.Resolver, read.Catalog.Binding.RuntimeDigest, out var rejectedCatalog,
                read.Catalog.Binding.SlotGeneration, source =>
                {
                    captures++;
                    return CharacterCreationPriorityGrantAuthority3563.Capture(invalid, source);
                }), scenario);
            Assert.AreEqual(1, captures, scenario);
            Assert.IsNotNull(rejectedCatalog, scenario);
            Assert.IsNotNull(rejectedCatalog.Autosofts, scenario + ": " + rejectedCatalog.AutosoftError);
            Assert.AreEqual(read.Catalog.Binding.SourceDigest, rejectedCatalog.Binding.SourceDigest, scenario);
            Assert.AreEqual(invalid.Document.AuxiliaryStateDigest, rejectedCatalog.Binding.AuxiliaryDigest, scenario);
            Assert.AreNotEqual(read.Catalog.Binding.AuxiliaryDigest, rejectedCatalog.Binding.AuxiliaryDigest, scenario);
            AssertLoadedAttackDenied(rejectedCatalog, scenario);
        }

        Assert.AreEqual(0, owners.ActiveLeases);
        var after = store.Get(saved.Id).Value!;
        Assert.AreEqual(saved.Document.Content, after.Document.Content);
        Assert.AreEqual(history, JsonSerializer.Serialize(after.Document.AuxiliaryState));
        Assert.AreEqual(saved.ContentRevision, after.ContentRevision);
        Assert.AreEqual(saved.SavedRevision, after.SavedRevision);
        Assert.IsNull(journal.Inspect(OwnerScope.LocalSingleUser, saved.Id.Value, reader => reader?.ReadOrigin()));

        // Production route: AttachAutosofts -> filesystem DroneAutosoft ->
        // SessionDroneAttackSources.Capture -> TryReadLoadedDroneAttack. Do not
        // substitute a hand-built catalog or call Capture with fabricated grants.
        var attack = SessionDroneAttackLoadoutQuery.Review("sr5", read.Catalog, selection);
        Assert.IsTrue(attack.LoadoutMatches, attack.LoadoutBlocker);
        Assert.IsNotNull(attack.Source);
        Assert.AreEqual(SessionDroneEquipmentState.Representable, attack.Source.EquipmentState);
        Assert.IsTrue(attack.CanRoll, attack.AttackBlocker);
        Assert.AreEqual(SessionDroneAttackReadiness.Ready, attack.Source.Readiness);
        Assert.AreEqual(6, attack.DicePool);
        Assert.AreEqual(7, attack.Source.Accuracy);
        Assert.IsFalse(SessionDroneAttackLoadoutQuery.Review("sr6", read.Catalog, selection).CanRoll);
    }
}
