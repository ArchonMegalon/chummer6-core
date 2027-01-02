using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed partial class InitialEdgeTests
{
    [TestMethod]
    public void First_edge_is_source_backed_read_only_and_survives_reopen()
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true);
        Finalize(fixture);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
        var journal = new FileSessionLedgerStore(fixture.Directory);
        var service = new WorkspaceCharacterCareerGearEquipmentService(store, fixture.Resolver, owners, journal);
        var saved = store.Get(fixture.WorkspaceId).Value!;
        var full = CharacterSheetDerivedQuery.Parse(saved, fixture.Resolver);
        Assert.IsNull(full.UnavailableReason);
        var review = service.ReadInitialEdge(owners.Capture(), saved.Id, saved.ContentRevision);
        Assert.IsNotNull(review);
        Assert.AreEqual(full.Attributes.Single(value => value.Name == "EDG").Total, review.State.Edge.TotalEdge);
        Assert.AreEqual(review.State.Edge.AvailableEdge, full.AvailableEdge);
        Assert.AreEqual(saved.Document.Content, store.Get(saved.Id).Value!.Document.Content,
            "Opening or declining the review must not spend Edge or enroll a session.");
        Assert.IsNull(journal.Inspect(owners.Current, saved.Id.Value, reader => reader?.ReadOrigin()));
        var reopened = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
        var current = reopened.Get(saved.Id).Value!;
        var freshService = new WorkspaceCharacterCareerGearEquipmentService(reopened, fixture.Resolver, owners,
            new FileSessionLedgerStore(fixture.Directory));
        var after = freshService.ReadInitialEdge(owners.Capture(), saved.Id, current.ContentRevision);
        Assert.IsNotNull(after);
        Assert.AreEqual(review.State.Edge, after.State.Edge);
        Assert.AreEqual(saved.ContentRevision, current.ContentRevision);
        Assert.AreEqual(current.ContentRevision, current.SavedRevision);
        Assert.IsNull(freshService.ReadInitialEdge(owners.Capture(), saved.Id, current.ContentRevision + 1));

    }

    [TestMethod]
    public void First_edge_refuses_owner_ABA_and_malformed_unrelated_source_without_writing()
    {
        using var fixture = CharacterCreationFinalizationServiceTests.ReadyContext.Create(includeGearReview: true,
            prepareSource: _ => { });
        Finalize(fixture);
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var stamp = owners.Capture();
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(fixture.Directory, fixture.Queries);
        var service = new WorkspaceCharacterCareerGearEquipmentService(store, fixture.Resolver, owners,
            new FileSessionLedgerStore(fixture.Directory));
        var saved = store.Get(fixture.WorkspaceId).Value!;
        var review = service.ReadInitialEdge(stamp, saved.Id, saved.ContentRevision);
        Assert.IsNotNull(review);
        owners.Set(new OwnerScope("other-initial-edge-test-owner"));
        owners.Set(OwnerScope.LocalSingleUser);
        Assert.IsNull(service.ReadInitialEdge(stamp, saved.Id, saved.ContentRevision));
        review = service.ReadInitialEdge(owners.Capture(), saved.Id, saved.ContentRevision);
        Assert.IsNotNull(review);
        string sourcePath = Path.Combine(fixture.Directory, "source", "data", "gear.xml");
        var timestamp = File.GetLastWriteTimeUtc(sourcePath);
        var malformed = File.ReadAllBytes(sourcePath);
        malformed[0] = 0;
        File.WriteAllBytes(sourcePath, malformed);
        File.SetLastWriteTimeUtc(sourcePath, timestamp);
        Assert.IsNull(service.ReadInitialEdge(owners.Capture(), saved.Id, saved.ContentRevision));
        Assert.AreEqual(saved.Document.Content, store.Get(saved.Id).Value!.Document.Content);
        Assert.AreEqual(saved.ContentRevision, store.Get(saved.Id).Value!.ContentRevision);
    }

    private static void Finalize(CharacterCreationFinalizationServiceTests.ReadyContext fixture)
    {
        var state = fixture.Finalizer.Load(new(fixture.WorkspaceId)).Value!;
        var cash = state.StartingCashSource is { } source
            ? new CharacterCreationStartingCashChoice(source.AuthorityDigest, source.Dice) : null;
        var review = fixture.Finalizer.Review(new(state.Binding) { StartingCash = cash }).Value!;
        Assert.IsTrue(review.CanConfirm);
        var result = fixture.Finalizer.Confirm(new(state.Binding, review.PreviewDigest, review.Plan!.PlanDigest,
            "initial-edge-native-finalization", true) { StartingCash = cash });
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, result.Outcome);
    }
}
