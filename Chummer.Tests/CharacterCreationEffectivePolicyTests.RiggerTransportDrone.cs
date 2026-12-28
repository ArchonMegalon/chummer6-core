using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RiggerTransportDrone_native_resources_A_mundane_starter_equipment_completes_applies_and_reopens(bool droneFirst)
    {
        // The ReviewedAmmo4731 fixture supplies real native Priority drafts, V4
        // source capture, Complete consumers, campaign authority and retained files.
        // Rigger is a product role, represented here by explicit skills and owned
        // transport/drone requirements; this is the Core journey, not a UI test.
        WithMixedAmmo4731(fixture =>
        {
            var originalRoot = XElement.Parse(fixture.Original.Document.Content);
            Assert.AreEqual(NativeSr5CreationProfiles.Priority, originalRoot.Element("settings")!.Value);
            Assert.AreEqual(CharacterCreationBuildMethods.Priority, originalRoot.Element("buildmethod")!.Value);
            var prerequisites = fixture.Inputs.Skills.PrerequisiteDraft;
            Assert.AreEqual("A", prerequisites.Assignments.Single(row =>
                row.CategoryId == CharacterCreationPriorityCategoryIds.Resources).Rank);
            Assert.IsTrue(string.Equals(CharacterCreationMagicResonanceKinds.Mundane,
                prerequisites.TalentSelection!.Value, StringComparison.OrdinalIgnoreCase));

            var driving = fixture.Inputs.Skills.Authority.ActiveSkills.Single(row =>
                row.SourceSkillId == "ae91a8a6-80e7-4f52-b9eb-21725a5528a4");
            var gunnery = fixture.Inputs.Skills.Authority.ActiveSkills.Single(row =>
                row.SourceSkillId == "58452cff-44ea-41c6-a554-28a869149b27");
            Assert.AreEqual("Pilot Ground Craft", driving.Name);
            Assert.AreEqual("Gunnery", gunnery.Name);
            var request = fixture.Request with { Selections = fixture.Request.Selections with
            {
                SkillAllocations = [.. fixture.Request.Selections.SkillAllocations,
                    new(driving.SourceSkillId, CharacterCreationSkillKinds.Active, 2, null, false),
                    new(gunnery.SourceSkillId, CharacterCreationSkillKinds.Active, 1, null, false)]
            } };
            var owner = fixture.Owners.Capture();
            var observation = fixture.Execution.ObserveCompletionVehicles(fixture.Inputs, request, owner.Owner.Value);
            Assert.IsNotNull(observation, "The native vehicle-aware capture must provide an owner-bound observation.");
            Assert.AreEqual(0, observation.Blockers.Count, string.Join(",", observation.Blockers));
            Assert.AreEqual(0, observation.Retained.Count, "Both chassis must be acquired during Creation.");
            Assert.AreEqual(fixture.Inputs.SnapshotDigest, observation.InputsDigest);
            Assert.AreEqual(fixture.Inputs.RuleSourceCaptureDigest, observation.SourceCaptureDigest);
            Assert.AreEqual(owner.Owner.Value, observation.OwnerId);
            Assert.IsTrue(observation.Catalog.Binding.Exact);
            Assert.AreEqual(NativeSr5CreationProfiles.Priority, observation.Catalog.Binding.ProfileId);

            var transport = observation.Catalog.Chassis.Single(row =>
                row.SourceId.Value == Guid.Parse("898906ec-f2b9-43a4-98ad-6f79230b9a0c"));
            var drone = observation.Catalog.Chassis.Single(row =>
                row.SourceId.Value == Guid.Parse("3be36e78-0786-45e6-bc72-6269b75c3f29"));
            Assert.AreEqual("Ford Americar (Sedan)", transport.Name);
            Assert.AreEqual(CharacterVehicleChassisKind.Vehicle, transport.Kind);
            Assert.AreEqual(4, transport.Seats);
            Assert.AreEqual(16000m, transport.Cost);
            Assert.AreEqual("Sikorsky-Bell Microskimmer (Microdrone)", drone.Name);
            Assert.AreEqual(CharacterVehicleChassisKind.Drone, drone.Kind);
            Assert.AreEqual(3, drone.Pilot);
            Assert.AreEqual(1000m, drone.Cost);
            foreach (var chassis in new[] { transport, drone })
            {
                Assert.AreEqual("SR5", chassis.SourceBook);
                Assert.AreEqual(CharacterVehicleChassisPosture.Stock, chassis.Posture);
                Assert.AreEqual(CharacterVehicleWorkshopProjectionStatus.Exact, chassis.ProjectionStatus,
                    chassis.Name + ": " + chassis.UnsupportedReason);
                Assert.IsTrue(observation.EnabledChassis.Contains(chassis.SourceId.Value));
                Assert.AreEqual("Sensor Array", chassis.FactoryGears.Single().Name);
            }
            var factoryInterface = drone.FactoryModifications.Single();
            Assert.AreEqual("Rigger Interface", factoryInterface.Name);
            Assert.AreEqual(Guid.Parse("354bd92f-dafc-42a4-979c-e3631be6cf45"), factoryInterface.SourceId.Value);

            var requirements = new CharacterCreationVehicleRequirements(
                CharacterCreationMobilityRequirement.OwnedTransport,
                CharacterCreationDroneRequirement.OwnedDrone, 3, 1, PermitPurchases: true);
            Guid[] purchases = droneFirst
                ? [drone.SourceId.Value, transport.SourceId.Value]
                : [transport.SourceId.Value, drone.SourceId.Value];
            request = request with { Selections = request.Selections with
            {
                Vehicles = new(owner.Owner.Value, observation.ObservationDigest, requirements, purchases)
            } };

            // Success must come from the full source-backed Complete evaluation,
            // not merely a workshop quote or an expected owner-graph rejection.
            var evaluated = AssertMixedAmmoReady4731(fixture, request);
            var vehicles = evaluated.Vehicles;
            Assert.IsNotNull(vehicles);
            Assert.IsTrue(vehicles.RequirementsSatisfied, string.Join(",", vehicles.Blockers));
            Assert.IsFalse(vehicles.NoPurchase);
            Assert.AreEqual(0, vehicles.Blockers.Count);
            Assert.AreEqual(observation.ObservationDigest, vehicles.ObservationDigest);
            Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(requirements), vehicles.RequirementsDigest);
            Assert.AreEqual(2, vehicles.Quotes.Count);
            CollectionAssert.AreEquivalent(purchases, vehicles.Quotes.Select(row => row.ChassisSourceId.Value).ToArray());
            Assert.AreEqual(17000m, vehicles.QuotedCost);
            Assert.AreEqual(450000m, evaluated.Balances.CreationNuyen);
            Assert.AreEqual(14m, evaluated.Balances.GearCost);
            Assert.AreEqual(410m, evaluated.Balances.LoadoutCost);
            Assert.AreEqual(0m, evaluated.Balances.LifestyleCost);
            Assert.AreEqual(432576m, vehicles.RemainingNuyen);
            Assert.AreEqual(vehicles.RemainingNuyen, evaluated.Balances.RemainingNuyen);
            foreach (var quote in vehicles.Quotes)
            {
                Assert.IsTrue(quote.Exact, string.Join(",", quote.Blockers));
                Assert.AreEqual(0, quote.Blockers.Count);
                Assert.AreEqual(observation.Catalog.Chassis.Single(row => row.SourceId == quote.ChassisSourceId).Cost,
                    quote.TotalCost, "Factory equipment is included in the chassis price.");
            }

            var calculation = Success425(fixture.Service.PrepareCompletionReviewWithCampaign(owner,
                fixture.Original.Id, request, fixture.Cash, MixedAmmoCampaign4731(fixture)));
            AssertMixedAmmoUnchanged4731(fixture);
            var review = Success425(fixture.Service.CompleteCompletionReviewWithCampaign(owner,
                fixture.Original.Id, request, fixture.Cash, calculation, MixedAmmoCampaign4731(fixture)));
            Assert.AreEqual(JsonSerializer.Serialize(request), JsonSerializer.Serialize(review.Proposal));
            Assert.AreEqual(evaluated.ReviewDigest, review.Projection.ReviewDigest);
            Assert.AreEqual(vehicles.RemainingNuyen, review.Projection.NuyenBeforeCarryover);
            Assert.AreEqual(review.Projection.CarriedNuyen + review.Projection.StartingNuyen,
                review.Projection.NuyenRemaining);
            Assert.AreEqual(fixture.Cash, review.Projection.StartingCash.Choice);
            var vehicleDeltas = review.Projection.OrderedDeltas.Where(row => row.Kind == "vehicle").ToArray();
            Assert.AreEqual(2, vehicleDeltas.Length);
            Assert.AreEqual(17000m, vehicleDeltas.Sum(row => row.NuyenCost));
            foreach (var quote in vehicles.Quotes)
            {
                var delta = vehicleDeltas.Single(row => row.TargetId == quote.VehicleInstanceId.Value.ToString("D"));
                Assert.AreEqual(quote.TotalCost, delta.NuyenCost);
                Assert.AreEqual(0m, delta.KarmaCost);
                Assert.AreEqual("1", delta.AfterValue);
            }
            var finalAmmoIds = MixedAmmoIds4731(fixture, evaluated, review.Projection.ReviewDigest);
            AssertMixedAmmoGraph4731(review.Projection.CharacterXml, fixture, review.Projection, finalAmmoIds);
            AssertRiggerTransportDroneInventory(review.Projection.CharacterXml, fixture, vehicles, [transport, drone]);
            AssertMixedAmmoUnchanged4731(fixture);

            var command = Command(review) with { IdempotencyKey = "rigger-transport-drone-" + droneFirst };
            Assert.IsTrue(CharacterCreationCompletionTransaction.IsConfirmed(command));
            var receipt = Success425(fixture.Service.ApplyReviewedWithCampaign(owner, review, command,
                CharacterCreationCampaignExecutionContext.Capture(fixture.Authority, CharacterCreationCampaignPhase.Apply)));
            Assert.AreEqual(fixture.Original.ContentRevision, receipt.PreviousContentRevision);
            Assert.AreEqual(fixture.Original.ContentRevision + 1, receipt.ContentRevision);
            Assert.AreEqual(0, fixture.Owners.ActiveLeases);

            var reopened = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
            foreach (var read in new[] { fixture.Store.Get(fixture.Original.Id), reopened.Get(fixture.Original.Id) })
            {
                Assert.IsTrue(read.Success, read.Error);
                var saved = read.Value!;
                Assert.AreEqual(fixture.Original.Id, saved.Id);
                Assert.AreEqual(receipt.ContentRevision, saved.ContentRevision);
                Assert.AreEqual(saved.ContentRevision, saved.SavedRevision);
                Assert.AreEqual(review.Projection.CharacterXml, saved.Document.Content);
                var savedRoot = XElement.Parse(saved.Document.Content);
                Assert.AreEqual(review.Projection.NuyenRemaining, decimal.Parse(
                    savedRoot.Element("nuyen")!.Value, CultureInfo.InvariantCulture));
                foreach (var (skillId, rating) in new[] { (driving.SourceSkillId, 2), (gunnery.SourceSkillId, 1) })
                {
                    var skill = savedRoot.Element("newskills")!.Element("skills")!.Elements("skill")
                        .Single(row => row.Element("suid")!.Value == skillId);
                    Assert.AreEqual(rating, int.Parse(skill.Element("base")!.Value, CultureInfo.InvariantCulture));
                    Assert.AreEqual("0", skill.Element("karma")!.Value);
                    Assert.AreNotEqual(Guid.Empty, Guid.Parse(skill.Element("guid")!.Value));
                }
                AssertMixedAmmoGraph4731(saved.Document.Content, fixture, review.Projection, finalAmmoIds);
                AssertRiggerTransportDroneInventory(saved.Document.Content, fixture, vehicles, [transport, drone]);
                Assert.AreEqual(JsonSerializer.Serialize(receipt), JsonSerializer.Serialize(saved.Document.AuxiliaryState
                    .CharacterCreationFinalizationReceipts!.Single().Receipt));
                var authority = saved.Document.AuxiliaryState.CharacterCreationFinalizationArchive!.CompletionAuthority!;
                Assert.AreEqual(fixture.Original.Document.Content, authority.RawCharacterXml);
                Assert.AreEqual(JsonSerializer.Serialize(request), JsonSerializer.Serialize(authority.Proposal));
            }
        });
    }

    private static void AssertRiggerTransportDroneInventory(string xml, MixedAmmoCase4731 fixture,
        CharacterCreationVehicleCompletionReview review, IReadOnlyList<CharacterVehicleWorkshopChassisEntry> chassis)
    {
        var root = XElement.Parse(xml);
        Assert.IsTrue(bool.Parse(root.Element("created")!.Value));
        var vehicles = root.Elements("vehicles").Single().Elements("vehicle").ToArray();
        Assert.AreEqual(2, vehicles.Length);
        CollectionAssert.AreEquivalent(chassis.Select(row => row.SourceId.Value).ToArray(),
            vehicles.Select(row => Guid.Parse(row.Element("sourceid")!.Value)).ToArray());
        foreach (var source in chassis)
        {
            var quote = review.Quotes.Single(row => row.ChassisSourceId == source.SourceId);
            var saved = vehicles.Single(row => Guid.Parse(row.Element("sourceid")!.Value) == source.SourceId.Value);
            Assert.AreNotEqual(Guid.Empty, quote.VehicleInstanceId.Value);
            Assert.AreEqual(quote.VehicleInstanceId.Value, Guid.Parse(saved.Element("guid")!.Value));
            // As in StockDroneCreation, compare the complete factory graph,
            // including source IDs, derived child IDs, costs and included flags.
            Assert.IsTrue(XNode.DeepEquals(CharacterVehicleStockSerializer.Create(source, quote.VehicleInstanceId), saved),
                source.Name + " must survive as exactly serialized stock equipment.");
            var sensor = saved.Element("gears")!.Elements("gear").Single();
            Assert.AreEqual("Sensor Array", sensor.Element("name")!.Value);
            Assert.AreEqual("0", sensor.Element("cost")!.Value);
            Assert.AreEqual(saved.Element("guid")!.Value, sensor.Element("parentid")!.Value);
            if (source.Kind == CharacterVehicleChassisKind.Drone)
            {
                Assert.IsTrue(int.Parse(saved.Element("pilot")!.Value, CultureInfo.InvariantCulture) >= 1);
                var modification = saved.Element("mods")!.Elements("mod").Single();
                Assert.AreEqual("Rigger Interface", modification.Element("name")!.Value);
                Assert.IsTrue(bool.Parse(modification.Element("included")!.Value));
            }
            else
                Assert.IsTrue(int.Parse(saved.Element("seats")!.Value, CultureInfo.InvariantCulture) >= 3);
        }
        var equipmentIds = root.Elements().Where(row => row.Name.LocalName is "vehicles" or "weapons" or "gears")
            .SelectMany(row => row.Descendants("guid")).Select(row => Guid.Parse(row.Value)).ToArray();
        Assert.IsTrue(equipmentIds.All(id => id != Guid.Empty));
        Assert.AreEqual(equipmentIds.Length, equipmentIds.Distinct().Count(), "Owned equipment identities must not collide.");

        var sourceContext = fixture.Resolver.TryCreateContext(xml);
        Assert.IsNotNull(sourceContext);
        Assert.IsTrue(sourceContext.TryResolveCareerSettingsProfile(out string settings, out _));
        Assert.IsTrue(CharacterSheetDerivedQuery.TryMetatype(root, sourceContext, out string metatype, out _, out Guid metatypeId));
        var checks = new List<Func<bool>>();
        var graph = CharacterSheetOwnerGraph.Resolve(root, sourceContext, checks,
            XElement.Parse(metatype), XElement.Parse(settings), metatypeId, out var evidence);
        Assert.AreSame(graph, evidence);
        Assert.AreEqual(2, graph.Vehicles3474.Count);
        foreach (var source in chassis)
        {
            var vehicle = graph.Vehicles3474.Single(row => row.SourceId == source.SourceId.Value);
            Assert.AreEqual(review.Quotes.Single(row => row.ChassisSourceId == source.SourceId).VehicleInstanceId.Value, vehicle.OwnerId);
            Assert.AreEqual(source.Kind, vehicle.Kind);
            Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(vehicle.SourceDigest));
        }
        Assert.IsTrue(checks.Count > 0);
        Assert.IsTrue(checks.All(check => check()), "Both owners must retain current source witnesses.");
    }
}
