using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    private static readonly Guid TableDoseTarget = Guid.Parse("669cd713-6a21-4df1-887b-7cae6e1d0666");
    private static readonly Guid TableDoseComponent = Guid.Parse("669cd713-6a21-4df1-887b-7cae6e1d0667");

    // Real catalog and production recipe acquisition, not an injected admitted
    // lifecycle plan. The 60-second duration is an explicitly labelled TEST GM
    // ruling; this test makes no claim that CF prescribes that duration.
    private static string TableDoseImport(string sources)
        => TableDoseImport(sources, Guid.Parse("33ae6b1c-62f6-4824-967d-0e2b37c7d1b9"));

    private static string TableDoseImport(string sources, Guid foundation)
    {
        string xml = CreatePriorityImport10101(sources);
        var resolver = new Chummer.Infrastructure.Xml.FileSystemCharacterSourceDataResolver(
            new Chummer.Infrastructure.Files.FileSystemContentOverlayCatalogService(sources, sources, null));
        var authority = new FileSystemCharacterCustomDrugAuthority(resolver);
        var preparation = authority.Prepare(xml, 1, CharacterCustomDrugContext.Career);
        Assert.IsTrue(preparation.Exact, string.Join(";", preparation.Blockers));
        var selection = new CharacterCustomDrugSelection("Dose466-Tank",
            new(Guid.Parse("b00a075a-2c2c-4816-bb4a-0d0a33d06370")), 1, false, false, 0,
            [new(new(foundation), 0)]);
        var quote = authority.Quote(preparation, selection);
        Assert.IsTrue(quote.Exact, quote.BlockReason);
        var acquired = authority.Commit(xml, 1, CharacterCustomDrugContext.Career,
            new(preparation.ContentRevision, preparation.CharacterDigest, preparation.CatalogDigest,
                preparation.RulesDigest, quote.QuoteDigest, "dose-table-regression-acquire", selection,
                new(TableDoseTarget), [TableDoseComponent]));
        Assert.IsTrue(acquired.Committed, acquired.BlockReason);
        return acquired.CharacterXml;
    }

    private static WorkspaceWizardResult DosePreview(SavedRunner f, WorkspaceWizardRequest request)
    {
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease) return f.Store.PreviewWizardMutation(f.Owners, stamp, lease!, request);
    }

    private static decimal TableDoseStock(WorkspaceStoredDocument saved) => decimal.Parse(
        XDocument.Parse(saved.Document.Content).Root!.Element("drugs")!.Elements("drug")
            .Single(d => d.Element("guid")!.Value == TableDoseTarget.ToString("D")).Element("quantity")!.Value,
        CultureInfo.InvariantCulture);

    private static WorkspaceWizardRequest TableDoseInspect(SavedRunner f, WorkspaceDrugDoseTableRuling? ruling)
        => new(f.Id, f.ReadCurrent().ContentRevision, Guid.NewGuid(), new WorkspaceDrugDoseInspect(TableDoseTarget,
            new("dose-table-test-campaign", 100), ruling));

    [TestMethod]
    public void DrugDose_real_Tank_recipe_table_ruling_consumes_last_unit_once_and_preserves_pending_aftermath_after_restart()
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: TableDoseImport);
        var original = f.ReadCurrent();
        Assert.AreEqual(1m, TableDoseStock(original));
        var inspect = TableDoseInspect(f, new(60, "Injection", "TEST GM decision, not a published duration", true, true));
        var review = DosePreview(f, inspect);
        Assert.AreEqual(WorkspaceWizardOutcome.Available, review.Outcome, review.Error);
        Assert.IsNull(review.Command, "Inspection is not a consumption command.");
        Assert.IsTrue(review.DrugDose!.CanApply);
        var request = review.DrugDose.ApplyRequest!;
        Assert.AreEqual(request, DosePreview(f, inspect with { OperationId = Guid.NewGuid() }).DrugDose!.ApplyRequest,
            "An inspection retry must return the same owner/revision-bound business operation.");
        var preview = DosePreview(f, request);
        Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
        Assert.IsNotNull(preview.Command);
        Assert.AreEqual(original.Document.Content, f.ReadCurrent().Document.Content);
        var applied = CommitRunContacts(f, preview.Command!); // same ordinary wizard commit service
        Assert.AreEqual(WorkspaceWizardOutcome.Applied, applied.Outcome, applied.Error);
        f.Reopen();
        var saved = f.ReadCurrent();
        Assert.AreEqual(original.ContentRevision + 1, saved.ContentRevision);
        Assert.AreEqual(saved.ContentRevision, saved.SavedRevision);
        Assert.AreEqual(0m, TableDoseStock(saved));
        Assert.AreEqual(1, WorkspaceDrugDoseLifecycle.Read(saved, f.Owners.Current)!.Instances.Count);
        Assert.AreEqual(WorkspaceDrugDosePhase.Pending, WorkspaceDrugDoseLifecycle.Project(saved, f.Owners.Current).Single().Phase);
        var replay = CommitRunContacts(f, preview.Command!);
        Assert.AreEqual(WorkspaceWizardOutcome.Replayed, replay.Outcome, replay.Error);
        Assert.AreEqual(applied.Receipt, replay.Receipt);
        Assert.AreEqual(0m, TableDoseStock(f.ReadCurrent()));
        Assert.AreEqual(WorkspaceWizardOutcome.Rejected, DosePreview(f, request with { OperationId = Guid.NewGuid() }).Outcome);

        foreach (long seconds in new[] { 109L, 169L })
        {
            saved = f.ReadCurrent();
            var old = WorkspaceDrugDoseLifecycle.Read(saved, f.Owners.Current)!.Time;
            var advance = WorkspaceDrugDoseLifecycle.CreateTimeRequest(saved, f.Owners.Current, old with { Seconds = seconds });
            var clock = DosePreview(f, advance);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, clock.Outcome, clock.Error);
            Assert.AreEqual(WorkspaceWizardOutcome.Applied, CommitRunContacts(f, clock.Command!).Outcome);
            f.Reopen();
            var projection = WorkspaceDrugDoseLifecycle.Project(f.ReadCurrent(), f.Owners.Current).Single();
            Assert.AreEqual(seconds == 109 ? WorkspaceDrugDosePhase.Active : WorkspaceDrugDosePhase.Expired, projection.Phase);
            Assert.AreEqual(seconds == 109 ? 4 : 0, projection.Contributions.Count);
            Assert.AreEqual(3, projection.TableEvidence!.OutstandingObligations.Count);
            Assert.AreEqual(6, projection.TableEvidence.AddictionRating);
            Assert.AreEqual(2, projection.TableEvidence.AddictionThreshold);
            Assert.AreEqual(0m, TableDoseStock(f.ReadCurrent()));
            Assert.AreEqual(WorkspaceWizardOutcome.Replayed, CommitRunContacts(f, clock.Command!).Outcome);
        }
        Assert.AreEqual(applied.Receipt, CommitRunContacts(f, preview.Command!).Receipt);
    }

    [TestMethod]
    public void DrugDose_missing_confirmation_changed_ruling_overflow_and_forged_digest_leave_real_stock_untouched()
    {
        using var f = new SavedRunner(false, createImport: TableDoseImport);
        string before = JsonSerializer.Serialize(f.ReadCurrent());
        var ruling = new WorkspaceDrugDoseTableRuling(60, "Injection", "TEST GM ruling", true, true);
        foreach (var invalid in new WorkspaceDrugDoseTableRuling?[]
        { null, ruling with { Confirmed = false }, ruling with { AcknowledgePendingAftermath = false },
            ruling with { DurationSeconds = 0 }, ruling with { DurationSeconds = long.MaxValue },
            ruling with { Delivery = "" }, ruling with { RulingReference = "" } })
        {
            var refused = DosePreview(f, TableDoseInspect(f, invalid));
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected, refused.Outcome);
            Assert.IsNull(refused.Command);
            Assert.IsFalse(refused.DrugDose!.CanApply);
        }
        var request = DosePreview(f, TableDoseInspect(f, ruling)).DrugDose!.ApplyRequest!;
        var apply = (WorkspaceDrugDoseApply)request.Action;
        foreach (var altered in new[]
        { apply with { PlanDigest = new string('a', 64) }, apply with { TableRuling = ruling with { DurationSeconds = 61 } } })
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected, DosePreview(f, request with { Action = altered }).Outcome);
        Assert.AreEqual(before, JsonSerializer.Serialize(f.ReadCurrent()));
        var oldCommand = DosePreview(f, request).Command!;
        var alias = new WorkspaceWizardRequest(f.Id, request.ExpectedContentRevision, Guid.NewGuid(), new WorkspaceAliasEdit("dose-revision-changed"));
        var aliasPreview = DosePreview(f, alias);
        Assert.AreEqual(WorkspaceWizardOutcome.Available, aliasPreview.Outcome, aliasPreview.Error);
        Assert.AreEqual(WorkspaceWizardOutcome.Applied, CommitRunContacts(f, aliasPreview.Command!).Outcome);
        Assert.AreEqual(WorkspaceWizardOutcome.Rejected, CommitRunContacts(f, oldCommand).Outcome);
        Assert.AreEqual(1m, TableDoseStock(f.ReadCurrent()));
        Assert.IsNull(WorkspaceDrugDoseLifecycle.Read(f.ReadCurrent(), f.Owners.Current));
    }

    [TestMethod]
    public void DrugDose_unreviewed_real_recipe_cannot_be_enabled_by_table_confirmation()
    {
        // Charmer is a real CF recipe, but this bounded profile does not admit it.
        using var f = new SavedRunner(false, createImport: sources => TableDoseImport(sources,
            Guid.Parse("8ec241f7-31c0-4655-80dd-3d4ce2a0b56d")));
        var result = DosePreview(f, TableDoseInspect(f, new(60, "Injection", "TEST GM ruling", true, true)));
        Assert.AreEqual(WorkspaceWizardOutcome.Rejected, result.Outcome);
        Assert.AreEqual("drug-dose-recipe-unsupported", result.DrugDose!.BlockerCode);
        Assert.IsFalse(result.DrugDose.CanApply);
        Assert.AreEqual(1m, TableDoseStock(f.ReadCurrent()));
    }
}
