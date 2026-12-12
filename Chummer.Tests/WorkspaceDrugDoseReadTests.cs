using System.Text;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Content;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Context = Chummer.Tests.WorkspaceDrugDoseLifecycleTests.Context;

namespace Chummer.Tests;

[TestClass]
public sealed class WorkspaceDrugDoseReadTests
{
    // Synthetic admitted lifecycle facts, with deliberately unavailable sheet
    // sources. This proves independent review/read plumbing, not pharmacology,
    // retained-source admission, or a supported drug's mechanical calculation.
    private static Context Create() => new(characterXml:
        $"<character><name>Dose reader</name><gameedition>SR5</gameedition><created>True</created>"
        + "<physicalcmfilled>0</physicalcmfilled><stuncmfilled>0</stuncmfilled>"
        + $"<drugs><drug><guid>{WorkspaceDrugDoseLifecycleTests.Target}</guid><quantity>1</quantity>"
        + "<recipe>synthetic-preserved</recipe></drug></drugs></character>",
        // Print admission requires the codec's canonical envelope even when
        // the synthetic fixture deliberately has no sheet calculation sources.
        payloadKind: Sr5WorkspaceCodec.Sr5PayloadKind);

    private static IRulesetWorkspaceCodecResolver Codecs() => new RulesetWorkspaceCodecResolver([
        new Sr5WorkspaceCodec(new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlCharacterSectionQueries(new CharacterSectionService(new MissingSources())),
            new XmlCharacterMetadataCommands(new CharacterFileService()))]);

    private static WorkspaceService Service(Context context) => new(context.Store, Codecs(), new WorkspaceImportRulesetDetector());

    private static CharacterSheetDerivedSection Sheet(Context context)
        => (CharacterSheetDerivedSection)Service(context).GetSection(context.Stamp.Owner, context.Id, "sheetderived")!;

    private static string Print(Context context)
    {
        var result = context.Store.PrintCurrent(context.Owners, context.Stamp, context.Lease,
            context.Id, context.Saved.ContentRevision, Codecs());
        Assert.IsTrue(result.Success, result.Error);
        return Encoding.UTF8.GetString(Convert.FromBase64String(result.Value!.ContentBase64));
    }

    [TestMethod]
    public void Ordinary_sheet_and_print_review_saved_phases_after_reload_without_writing_or_applying_modifiers()
    {
        using var context = Create();
        string baseline = JsonSerializer.Serialize(Sheet(context));
        Assert.IsFalse(baseline.Contains("DrugDoseReview", StringComparison.Ordinal));
        context.Apply();
        foreach (var (time, phase) in new[] {
            (100L, WorkspaceDrugDosePhase.Pending), (110L, WorkspaceDrugDosePhase.Active), (120L, WorkspaceDrugDosePhase.Expired) })
        {
            if (time > 100) context.Advance(time);
            context.Reopen();
            string path = Path.Combine(context.DirectoryPath, "workspaces", context.Id.Value + ".json");
            byte[] before = File.ReadAllBytes(path);
            DateTime timestamp = File.GetLastWriteTimeUtc(path);
            var sheet = Sheet(context);
            var dose = sheet.DrugDoseReview!.Single();
            Assert.AreEqual(Context.ApplicationId, dose.ApplicationId);
            Assert.AreEqual(phase, dose.Phase);
            Assert.AreEqual(phase == WorkspaceDrugDosePhase.Active ? 1 : 0, dose.Contributions.Count);
            if (phase == WorkspaceDrugDosePhase.Active)
            {
                Assert.AreEqual("synthetic-attribute", dose.Contributions.Single().Target);
                Assert.AreEqual(1m, dose.Contributions.Single().Delta);
            }
            Assert.AreEqual(baseline, JsonSerializer.Serialize(sheet with { DrugDoseReview = null }),
                "A review must not manufacture sheet modifiers, totals or calculation authority.");
            var wire = JsonSerializer.Deserialize<CharacterSheetDerivedSection>(JsonSerializer.Serialize(sheet))!;
            Assert.AreEqual(phase, wire.DrugDoseReview!.Single().Phase);
            string html = Print(context);
            StringAssert.Contains(html, "Saved dose review");
            StringAssert.Contains(html, phase.ToString());
            StringAssert.Contains(html, "This review does not apply contributions to sheet totals");
            Assert.AreEqual(phase == WorkspaceDrugDosePhase.Active,
                html.Contains("synthetic-attribute: +1", StringComparison.Ordinal));
            var ordinaryPrint = Service(context).Print(context.Stamp.Owner, context.Id);
            Assert.IsTrue(ordinaryPrint.Success, ordinaryPrint.Error);
            string ordinaryHtml = Encoding.UTF8.GetString(Convert.FromBase64String(ordinaryPrint.Value!.ContentBase64));
            StringAssert.Contains(ordinaryHtml, "Saved dose review");
            StringAssert.Contains(ordinaryHtml, phase.ToString());
            Assert.AreEqual(phase == WorkspaceDrugDosePhase.Active,
                ordinaryHtml.Contains("synthetic-attribute: +1", StringComparison.Ordinal));
            Assert.AreEqual(0m, context.Quantity);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
            Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(path));
        }
    }

    [TestMethod]
    public void Owner_leased_Play_read_carries_review_and_expiry_without_mechanical_authority()
    {
        using var context = Create();
        var source = new Observation(context);
        var resolver = new WorkspaceSessionPlayAuthorityResolver(Service(context), new Runtime(), new Profiles(),
            new MissingSources(), source);
        SessionPlayAuthority Read() => resolver.ResolveWithOwnerLease(context.Owners, context.Stamp, context.Lease, context.Id.Value);
        var legacy = Read();
        Assert.IsNull(legacy.Derived.DrugDoseReview);
        Assert.IsFalse(legacy.Diagnostics.Any(value => value.Code == "drug-dose-review-only"));
        context.Apply();
        foreach (long time in new[] { 110L, 120L })
        {
            context.Advance(time);
            context.Reopen();
            string before = JsonSerializer.Serialize(context.Saved);
            var play = Read();
            var review = play.Derived.DrugDoseReview!.Single();
            Assert.AreEqual(time == 110 ? WorkspaceDrugDosePhase.Active : WorkspaceDrugDosePhase.Expired, review.Phase);
            Assert.AreEqual(time == 110 ? 1 : 0, review.Contributions.Count);
            Assert.AreEqual(JsonSerializer.Serialize(Sheet(context).DrugDoseReview), JsonSerializer.Serialize(play.Derived.DrugDoseReview));
            Assert.AreEqual(JsonSerializer.Serialize(legacy.Derived), JsonSerializer.Serialize(play.Derived with { DrugDoseReview = null }));
            var notice = play.Diagnostics.Single(value => value.Code == "drug-dose-review-only");
            Assert.IsFalse(notice.AuthorizesMutation);
            StringAssert.Contains(notice.Message, "Automatic published-rule dose resolution remains unavailable");
            Assert.AreEqual(before, JsonSerializer.Serialize(context.Saved));
        }
        Assert.AreEqual(3, source.Reads);
    }

    [TestMethod]
    public void Review_rejects_foreign_owner_workspace_edition_and_duplicate_or_tampered_lifecycle()
    {
        using var context = Create();
        context.Apply();
        context.Advance(110);
        var saved = context.Saved;
        var sheet = Sheet(context);
        Assert.IsNull(Service(context).GetSection(new OwnerScope("another-owner"), context.Id, "sheetderived"));
        void Refuse(WorkspaceStoredDocument observation, OwnerScope owner) =>
            Assert.ThrowsExactly<InvalidOperationException>(() => WorkspaceDrugDoseLifecycle.ProjectSheetReview(observation, owner, sheet));
        Refuse(saved, new OwnerScope("another-owner"));
        Refuse(saved with { Id = new("another-runner") }, context.Stamp.Owner);
        Refuse(saved with { Document = saved.Document with { State = saved.Document.State with { RulesetId = "sr6" } } }, context.Stamp.Owner);
        var state = WorkspaceDrugDoseLifecycle.Read(saved, context.Stamp.Owner)!;
        foreach (var invalid in new[] {
            state with { Instances = [state.Instances.Single(), state.Instances.Single()] },
            state with { Time = state.Time with { Seconds = 999 } } })
        {
            // Rehash to prove the reader rejects semantic/receipt conflicts,
            // rather than relying only on a stale outer checksum.
            var resigned = invalid with { Digest = WorkspaceWizardTransaction.Hash(invalid with { Digest = "" }) };
            var data = new Dictionary<string, JsonElement>(saved.Document.AuxiliaryState.ExtensionData!)
                { [WorkspaceDrugDoseLifecycle.StateKey] = JsonSerializer.SerializeToElement(resigned) };
            Refuse(saved with { Document = saved.Document with { State = saved.Document.State with {
                AuxiliaryState = saved.Document.AuxiliaryState with { ExtensionData = data } } } }, context.Stamp.Owner);
        }
        var resolver = new WorkspaceSessionPlayAuthorityResolver(Service(context), new Runtime(), new Profiles(), new MissingSources());
        Assert.ThrowsExactly<SessionPlayException>(() => resolver.ResolveObserved5262(context.Stamp.Owner,
            "another-runner", saved, new MissingSources(), false));
    }

    [TestMethod]
    public void Legacy_runner_has_no_review_field_or_dose_heading()
    {
        using var context = Create();
        Assert.IsNull(Sheet(context).DrugDoseReview);
        Assert.IsFalse(Print(context).Contains("Saved dose", StringComparison.Ordinal));
        Assert.IsNull(context.Saved.Document.AuxiliaryState.ExtensionData);
    }

    private sealed class MissingSources : ICharacterSourceDataResolver
    {
        public ICharacterSourceDataContext? TryCreateContext(string characterXml) => null;
    }

    private sealed class Runtime : IActiveRuntimeStatusService
    {
        public ActiveRuntimeStatusProjection? GetActiveProfileStatus(OwnerScope owner, string? rulesetId = null)
            => new("synthetic-profile", "Synthetic", "sr5", "synthetic-runtime", "installed");
    }

    private sealed class Profiles : ISessionProfileSelectionStore
    {
        public SessionProfileBinding? Get(OwnerScope owner, string characterId) => null;
        public IReadOnlyList<SessionProfileBinding> List(OwnerScope owner) => [];
        public SessionProfileBinding Upsert(OwnerScope owner, SessionProfileBinding binding) => throw new NotSupportedException();
    }

    private sealed class Observation(Context context) : ISessionPlayWorkspaceAuthoritySource
    {
        internal int Reads;
        public SessionPlayAuthority Read(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
            IOwnerContextLease lease, string characterId,
            Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, SessionPlayAuthority> project)
        {
            Assert.AreEqual(context.Stamp, owners.Capture());
            Assert.AreEqual(expected, lease.Stamp);
            Assert.AreEqual(context.Id.Value, characterId);
            Reads++;
            return project(context.Saved, new MissingSources(), "synthetic-environment");
        }
    }
}
