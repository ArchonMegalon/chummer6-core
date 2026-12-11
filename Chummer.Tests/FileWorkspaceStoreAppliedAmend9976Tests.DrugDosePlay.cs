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
            if (phase == WorkspaceDrugDosePhase.Active)
            {
                var origin = new SessionPlayOrigin("dose-test", play, DateTimeOffset.UnixEpoch);
                var damage = new SessionEventEnvelope("dose-test-damage", origin.OverlayId, play.Binding.Version,
                    "test-device", play.Binding.OwnerId, 1, SessionEventTypes.TrackerIncrement,
                    new Dictionary<string, RulesetCapabilityValue> {
                        ["trackerId"] = new(RulesetCapabilityValueKinds.String, StringValue: "physical"),
                        ["amount"] = new(RulesetCapabilityValueKinds.Integer, IntegerValue: 3) }, DateTimeOffset.UnixEpoch);
                var wounded = SessionPlayReducer.Replay(origin, [damage], "wounded");
                Assert.IsNull(wounded.Play!.Derived.Skills.Single(s => s.Name == "Con").DicePool);
                Assert.IsNull(wounded.Play.Derived.Skills.Single(s => s.Name == "Negotiation").DicePool);
                StringAssert.Contains(wounded.Play.Derived.Skills.Single(s => s.Name == "Con").UnavailableReason!, "High Pain Tolerance");
            }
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
