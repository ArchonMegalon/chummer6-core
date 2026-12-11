using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Content;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Content;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    private static string SocialDoseImport(string sources)
    {
        var root = XElement.Parse(TableDoseImport(sources));
        foreach (var attribute in root.Element("attributes")!.Elements("attribute"))
            if (attribute.Element("name")!.Value is "BOD" or "CHA" or "WIL" or "LOG")
                attribute.Element("base")!.Value = "2"; // Natural 3, within the admitted Human ranges.
        var catalog = XDocument.Load(Path.Combine(sources, "data", "skills.xml"));
        var skills = root.Element("newskills")!.Element("skills")!;
        foreach (var (name, rating) in new[] { ("Con", 2), ("Negotiation", 4) })
        {
            var source = catalog.Descendants("skills").Elements("skill").Single(s => s.Element("name")?.Value == name);
            skills.Add(new XElement("skill", new XElement("suid", source.Element("id")!.Value),
                new XElement("guid", Guid.NewGuid()), new XElement("name", name),
                new XElement("isknowledge", false), new XElement("base", rating), new XElement("karma", 0),
                new XElement("specs")));
        }
        return root.ToString(SaveOptions.DisableFormatting);
    }

    private static SessionPlayAuthority DosePlayRead(SavedRunner f)
    {
        var sources = f.Resolver();
        var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new DosePlayRuntime(), new DosePlayProfiles(),
            sources, new WorkspaceSessionPlaySource(f.Store, sources));
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease) return resolver.ResolveWithOwnerLease(f.Owners, stamp, lease!, f.Id.Value);
    }

    private static SessionOverlaySnapshot ReplayDoseDamage(SessionPlayAuthority play, int physical, int stun)
    {
        var origin = new SessionPlayOrigin("dose-test", play, DateTimeOffset.UnixEpoch);
        var events = new List<SessionEventEnvelope>();
        foreach (var (track, amount) in new[] { ("physical", physical), ("stun", stun) })
            if (amount > 0) events.Add(new("dose-damage-" + track, origin.OverlayId, play.Binding.Version,
                "test-device", play.Binding.OwnerId, events.Count + 1, SessionEventTypes.TrackerIncrement,
                new Dictionary<string, RulesetCapabilityValue> {
                    ["trackerId"] = new(RulesetCapabilityValueKinds.String, StringValue: track),
                    ["amount"] = new(RulesetCapabilityValueKinds.Integer, IntegerValue: amount) }, DateTimeOffset.UnixEpoch)
                { ParentEventId = events.LastOrDefault()?.EventId });
        return SessionPlayReducer.Replay(origin, events, "wounded");
    }

    [TestMethod]
    public void DrugDose_real_saved_Play_social_pools_follow_confirmed_clock_and_reopens_without_changing_allocations()
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: SocialDoseImport,
            owner: new OwnerScope("dose-play-account"));
        using var other = new SavedRunner(false, authenticatedHistory: true, createImport: SocialDoseImport,
            owner: new OwnerScope("dose-play-account"));
        var before = DosePlayRead(f);
        Assert.IsNull(before.Derived.UnavailableReason, before.Derived.UnavailableReason);
        var untouched = JsonSerializer.Serialize(DosePlayRead(other));
        string attributes = XElement.Parse(f.ReadCurrent().Document.Content).Element("attributes")!.ToString();
        void Check(SessionPlayAuthority play, int con, int negotiation, int limit)
        {
            Assert.AreEqual(con, play.Derived.Skills.Single(s => s.Name == "Con").DicePool);
            Assert.AreEqual(negotiation, play.Derived.Skills.Single(s => s.Name == "Negotiation").DicePool);
            Assert.AreEqual(limit, play.Derived.SocialLimit);
            Assert.AreEqual(JsonSerializer.Serialize(before.Derived.Attributes), JsonSerializer.Serialize(play.Derived.Attributes));
            Assert.AreEqual(attributes, XElement.Parse(f.ReadCurrent().Document.Content).Element("attributes")!.ToString());
            Assert.AreEqual(untouched, JsonSerializer.Serialize(DosePlayRead(other)));
        }
        Check(before, 5, 7, 5);
        var inspect = TableDoseInspect(f, new(60, "Injection", "TEST GM duration only", true, true));
        var review = DosePreview(f, inspect);
        Assert.IsTrue(review.DrugDose!.CanApply, review.Error);
        Check(DosePlayRead(f), 5, 7, 5); // Suggested/reviewed is still inactive.
        var apply = DosePreview(f, review.DrugDose.ApplyRequest!);
        Assert.AreEqual(WorkspaceWizardOutcome.Applied, CommitRunContacts(f, apply.Command!).Outcome);
        foreach (var (seconds, phase, con, negotiation, limit) in new[] {
            (100L, WorkspaceDrugDosePhase.Pending, 5, 7, 5),
            (109L, WorkspaceDrugDosePhase.Active, 3, 5, 4),
            (169L, WorkspaceDrugDosePhase.Expired, 5, 7, 5) })
        {
            if (seconds > 100)
            {
                var saved = f.ReadCurrent();
                var clock = WorkspaceDrugDoseLifecycle.Read(saved, f.Owners.Current)!.Time;
                var advance = DosePreview(f, WorkspaceDrugDoseLifecycle.CreateTimeRequest(saved, f.Owners.Current,
                    clock with { Seconds = seconds }));
                Assert.AreEqual(WorkspaceWizardOutcome.Applied, CommitRunContacts(f, advance.Command!).Outcome);
            }
            f.Reopen();
            string savedBeforeRead = JsonSerializer.Serialize(f.ReadCurrent());
            var play = DosePlayRead(f);
            Check(play, con, negotiation, limit);
            Assert.AreEqual(phase, play.Derived.DrugDoseReview!.Single().Phase);
            Assert.AreEqual(phase == WorkspaceDrugDosePhase.Active, play.Diagnostics.Any(d => d.Code == "drug-dose-play-pools"));
            Assert.AreEqual(0m, TableDoseStock(f.ReadCurrent()));
            Assert.AreEqual(savedBeforeRead, JsonSerializer.Serialize(f.ReadCurrent()), "Projection must not write.");
            // Genuine production replay consumes the changed pools without another dose addition.
            var snapshot = SessionPlayReducer.Replay(new SessionPlayOrigin("dose-test", play, DateTimeOffset.UnixEpoch), [], "read");
            Assert.AreEqual(con, snapshot.Play!.Derived.Skills.Single(s => s.Name == "Con").DicePool);
            Assert.AreEqual(negotiation, snapshot.Play.Derived.Skills.Single(s => s.Name == "Negotiation").DicePool);
            // Independent expectations: each track rounds separately, after the
            // accepted three-box offset. No inferred cap or pooled damage sum.
            foreach (var (physical, stun, ordinaryWound, doseWound) in new[] {
                (0, 0, 0, 0), (2, 2, 0, 0), (3, 0, -1, 0), (0, 3, -1, 0),
                (5, 5, -2, 0), (6, 0, -2, -1), (6, 6, -4, -2), (9, 9, -6, -4), (10, 10, -6, -4) })
            {
                var wounded = ReplayDoseDamage(play, physical, stun);
                int wound = phase == WorkspaceDrugDosePhase.Active ? doseWound : ordinaryWound;
                Assert.AreEqual(Math.Max(0, con + wound), wounded.Play!.Derived.Skills.Single(s => s.Name == "Con").DicePool);
                Assert.AreEqual(Math.Max(0, negotiation + wound), wounded.Play.Derived.Skills.Single(s => s.Name == "Negotiation").DicePool);
                Assert.AreEqual(ordinaryWound, wounded.Play.Derived.Condition!.WoundModifier,
                    "The bounded social projection must not rewrite the raw condition or other actions.");
                Assert.AreEqual(physical, wounded.Trackers.Single(t => t.Definition.TrackerId == "physical").CurrentValue);
                Assert.AreEqual(stun, wounded.Trackers.Single(t => t.Definition.TrackerId == "stun").CurrentValue);
                Assert.AreEqual(limit, wounded.Play.Derived.SocialLimit);
                if (phase == WorkspaceDrugDosePhase.Active)
                {
                    Assert.AreEqual(3, play.Derived.DrugDoseSocialTolerance!.AcceptedRating,
                        play.Derived.DrugDoseSocialTolerance.UnavailableReason);
                    Assert.AreEqual(0, play.Derived.DrugDoseSocialTolerance.ExistingRating);
                    Assert.AreEqual(3, play.Derived.DrugDoseSocialTolerance.RatingLimit);
                }
                else Assert.IsNull(play.Derived.DrugDoseSocialTolerance);
            }
            Assert.AreEqual(savedBeforeRead, JsonSerializer.Serialize(f.ReadCurrent()), "Damage replay must not write.");
            Console.WriteLine($"dose clock={seconds} {phase}: Con={con}, Negotiation={negotiation}, Social={limit}");
        }
    }

    [TestMethod]
    public void DrugDose_zero_effective_Charisma_disables_the_skill_instead_of_adding_to_a_final_pool()
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: sources => {
            var root = XElement.Parse(SocialDoseImport(sources));
            root.Element("attributes")!.Elements("attribute").Single(a => a.Element("name")!.Value == "CHA")
                .Element("base")!.Value = "0";
            return root.ToString(SaveOptions.DisableFormatting);
        });
        Assert.AreEqual(3, DosePlayRead(f).Derived.Skills.Single(s => s.Name == "Con").DicePool);
        var review = DosePreview(f, TableDoseInspect(f, new(60, "Injection", "TEST GM duration only", true, true)));
        var apply = DosePreview(f, review.DrugDose!.ApplyRequest!);
        Assert.AreEqual(WorkspaceWizardOutcome.Applied, CommitRunContacts(f, apply.Command!).Outcome);
        var saved = f.ReadCurrent();
        var clock = WorkspaceDrugDoseLifecycle.Read(saved, f.Owners.Current)!.Time;
        var advance = DosePreview(f, WorkspaceDrugDoseLifecycle.CreateTimeRequest(saved, f.Owners.Current, clock with { Seconds = 109 }));
        Assert.AreEqual(WorkspaceWizardOutcome.Applied, CommitRunContacts(f, advance.Command!).Outcome);
        f.Reopen();
        var play = DosePlayRead(f);
        Assert.AreEqual(0, play.Derived.Skills.Single(s => s.Name == "Con").DicePool);
        Assert.AreEqual(0, play.Derived.Skills.Single(s => s.Name == "Negotiation").DicePool);
        Assert.AreEqual(1, play.Derived.Attributes.Single(a => a.Name == "CHA").Total,
            "The baseline attribute sheet is outside this bounded action projection.");
    }

    private static SessionPlayAuthority ActivateSocialDose(SavedRunner f)
    {
        var review = DosePreview(f, TableDoseInspect(f, new(60, "Injection", "TEST GM duration only", true, true)));
        var apply = DosePreview(f, review.DrugDose!.ApplyRequest!);
        Assert.AreEqual(WorkspaceWizardOutcome.Applied, CommitRunContacts(f, apply.Command!).Outcome);
        AdvanceSocialDose(f, 109);
        return DosePlayRead(f);
    }

    [TestMethod]
    public void DrugDose_already_injured_saved_runner_uses_retained_tracks_and_loses_tolerance_at_expiry()
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: sources => {
            var root = XElement.Parse(SocialDoseImport(sources));
            root.SetElementValue("physicalcmfilled", 6);
            root.SetElementValue("stuncmfilled", 0);
            return root.ToString(SaveOptions.DisableFormatting);
        });
        void Check(SessionPlayAuthority play, int con, int negotiation)
        {
            string saved = JsonSerializer.Serialize(f.ReadCurrent());
            var snapshot = SessionPlayReducer.Replay(new SessionPlayOrigin("saved-injury", play, DateTimeOffset.UnixEpoch), [], "read");
            Assert.AreEqual(con, snapshot.Play!.Derived.Skills.Single(s => s.Name == "Con").DicePool);
            Assert.AreEqual(negotiation, snapshot.Play.Derived.Skills.Single(s => s.Name == "Negotiation").DicePool);
            Assert.AreEqual(6, snapshot.Trackers.Single(t => t.Definition.TrackerId == "physical").CurrentValue);
            Assert.AreEqual(0, snapshot.Trackers.Single(t => t.Definition.TrackerId == "stun").CurrentValue);
            Assert.AreEqual(-2, snapshot.Play.Derived.Condition!.WoundModifier);
            Assert.AreEqual(saved, JsonSerializer.Serialize(f.ReadCurrent()));
        }
        Check(DosePlayRead(f), 3, 5);
        Check(ActivateSocialDose(f), 2, 4);
        AdvanceSocialDose(f, 169);
        Check(DosePlayRead(f), 3, 5);
    }

    private static void AdvanceSocialDose(SavedRunner f, long seconds)
    {
        var saved = f.ReadCurrent();
        var clock = WorkspaceDrugDoseLifecycle.Read(saved, f.Owners.Current)!.Time;
        var advance = DosePreview(f, WorkspaceDrugDoseLifecycle.CreateTimeRequest(saved, f.Owners.Current, clock with { Seconds = seconds }));
        Assert.AreEqual(WorkspaceWizardOutcome.Applied, CommitRunContacts(f, advance.Command!).Outcome);
        f.Reopen();
    }

    private static string SocialDosePersonalToleranceImport(string sources, int cap)
    {
        var root = XElement.Parse(SocialDoseImport(sources));
        string path = Path.Combine(sources, "data", "qualities.xml");
        var catalog = XDocument.Load(path);
        var source = catalog.Descendants("quality").Single(q => q.Element("name")?.Value == "High Pain Tolerance");
        // A selected literal source variant, not a hardcoded claim about stock SR5.
        source.Element("limit")!.Value = cap.ToString(System.Globalization.CultureInfo.InvariantCulture);
        catalog.Save(path);
        var id = Guid.NewGuid();
        Assert.IsTrue(Chummer.Application.Characters.CharacterCreationLegacySourceProjector.TryBuildCareerQualityInstance(
            source.ToString(SaveOptions.DisableFormatting), Guid.Parse(source.Element("id")!.Value), id,
            null, true, out _, out var quality, out var improvements, importedCareerEffects5698: true));
        root.Element("qualities")!.Add(quality);
        root.Element("improvements")!.Add(improvements);
        return root.ToString(SaveOptions.DisableFormatting);
    }

    [TestMethod]
    public void DrugDose_personal_tolerance_respects_stock_limit_and_selected_literal_limit_variant()
    {
        foreach (int cap in new[] { 3, 4 })
        {
            using var f = new SavedRunner(false, authenticatedHistory: true,
                createImport: sources => SocialDosePersonalToleranceImport(sources, cap));
            var before = DosePlayRead(f);
            Assert.IsNull(before.Derived.UnavailableReason, before.Derived.UnavailableReason);
            Assert.AreEqual(1m, before.Derived.Condition!.ThresholdOffset);
            var woundedBefore = ReplayDoseDamage(before, 4, 4);
            Assert.AreEqual(3, woundedBefore.Play!.Derived.Skills.Single(s => s.Name == "Con").DicePool);
            Assert.AreEqual(5, woundedBefore.Play.Derived.Skills.Single(s => s.Name == "Negotiation").DicePool);
            var active = ActivateSocialDose(f);
            var saved = JsonSerializer.Serialize(f.ReadCurrent());
            var evidence = active.Derived.DrugDoseSocialTolerance!;
            Assert.AreEqual(1, evidence.ExistingRating);
            Assert.AreEqual(cap, evidence.RatingLimit);
            Assert.AreEqual(3, evidence.RequestedRating);
            var wounded = ReplayDoseDamage(active, 4, 4);
            if (cap == 3)
            {
                Assert.IsNull(evidence.AcceptedRating);
                Assert.IsNull(wounded.Play!.Derived.Skills.Single(s => s.Name == "Con").DicePool);
                Assert.IsNull(wounded.Play.Derived.Skills.Single(s => s.Name == "Negotiation").DicePool);
                StringAssert.Contains(evidence.UnavailableReason!, "exceeds the selected limit 3");
                Assert.IsTrue(active.Diagnostics.Any(d => d.Code == "drug-dose-tolerance-unavailable"));
                Assert.IsNull(active.Derived.Skills.Single(s => s.Name == "Con").DicePool);
                Assert.IsNull(active.Derived.SocialLimit);
            }
            else
            {
                Assert.AreEqual(3, evidence.AcceptedRating, evidence.UnavailableReason);
                Assert.AreEqual(4m, evidence.Condition!.ThresholdOffset);
                Assert.AreEqual(3, wounded.Play!.Derived.Skills.Single(s => s.Name == "Con").DicePool);
                Assert.AreEqual(5, wounded.Play.Derived.Skills.Single(s => s.Name == "Negotiation").DicePool);
                var heavier = ReplayDoseDamage(active, 7, 7);
                Assert.AreEqual(1, heavier.Play!.Derived.Skills.Single(s => s.Name == "Con").DicePool);
                Assert.AreEqual(3, heavier.Play.Derived.Skills.Single(s => s.Name == "Negotiation").DicePool);
            }
            Assert.AreEqual(1m, active.Derived.Condition!.ThresholdOffset);
            Assert.AreEqual(JsonSerializer.Serialize(before.Derived.Attributes), JsonSerializer.Serialize(active.Derived.Attributes));
            Assert.AreEqual(saved, JsonSerializer.Serialize(f.ReadCurrent()));
            AdvanceSocialDose(f, 169);
            var expired = DosePlayRead(f);
            Assert.IsNull(expired.Derived.DrugDoseSocialTolerance);
            Assert.AreEqual(3, ReplayDoseDamage(expired, 4, 4).Play!.Derived.Skills.Single(s => s.Name == "Con").DicePool);
            Assert.AreEqual(5, ReplayDoseDamage(expired, 4, 4).Play!.Derived.Skills.Single(s => s.Name == "Negotiation").DicePool);
        }
    }

    [TestMethod]
    public void DrugDose_unknown_selected_tolerance_bonus_withholds_only_social_projection()
    {
        foreach (string bonus in new[] {
            "<conditionmonitor><sharedthresholdoffset>1</sharedthresholdoffset></conditionmonitor>",
            // Native/Core expressions do not interpret grouped digits as a scalar.
            "<conditionmonitor><thresholdoffset>1,2</thresholdoffset></conditionmonitor>" })
        {
            using var f = new SavedRunner(false, authenticatedHistory: true, createImport: sources => {
                string xml = SocialDoseImport(sources);
                string path = Path.Combine(sources, "data", "qualities.xml");
                var catalog = XDocument.Load(path);
                var quality = catalog.Descendants("quality").Single(q => q.Element("name")?.Value == "High Pain Tolerance");
                quality.Element("bonus")!.ReplaceNodes(XElement.Parse(bonus));
                catalog.Save(path);
                return xml;
            });
            var active = ActivateSocialDose(f);
            string saved = JsonSerializer.Serialize(f.ReadCurrent());
            Assert.IsNull(active.Derived.Skills.Single(s => s.Name == "Con").DicePool);
            Assert.IsNull(active.Derived.Skills.Single(s => s.Name == "Negotiation").DicePool);
            Assert.IsNull(active.Derived.DrugDoseSocialTolerance!.AcceptedRating);
            StringAssert.Contains(active.Derived.DrugDoseSocialTolerance.UnavailableReason!, "selected quality bonus");
            Assert.IsTrue(active.Diagnostics.Any(d => d.Code == "drug-dose-tolerance-unavailable"));
            var injured = ReplayDoseDamage(active, 3, 0).Play!.Derived;
            Assert.IsNull(injured.Skills.Single(s => s.Name == "Con").DicePool);
            Assert.IsNull(injured.Skills.Single(s => s.Name == "Negotiation").DicePool);
            Assert.IsNull(injured.SocialLimit);
            Assert.IsNotNull(injured.DefensePool);
            Assert.AreEqual(saved, JsonSerializer.Serialize(f.ReadCurrent()));
        }
    }

    private sealed class DosePlayRuntime : IActiveRuntimeStatusService
    {
        public ActiveRuntimeStatusProjection? GetActiveProfileStatus(OwnerScope owner, string? rulesetId = null)
            => new("dose-test-runtime", "Test runtime", "sr5", "dose-test-runtime", "installed");
    }
    private sealed class DosePlayProfiles : ISessionProfileSelectionStore
    {
        public SessionProfileBinding? Get(OwnerScope owner, string characterId) => null;
        public IReadOnlyList<SessionProfileBinding> List(OwnerScope owner) => [];
        public SessionProfileBinding Upsert(OwnerScope owner, SessionProfileBinding binding) => throw new NotSupportedException();
    }
}
