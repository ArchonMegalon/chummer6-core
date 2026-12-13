using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Workspaces;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class Sr6LifePathTests
{
    [TestMethod]
    public void Profile_before_chapters_keeps_the_same_draft_loadable()
    {
        using var fixture = new Fixture(checkpoint: true);
        var before = fixture.Read();
        var request = ProfileRequest(fixture);
        var result = fixture.Service.ConfirmLifePathProfile(fixture.Stamp, request);
        Assert.IsNotNull(result.Value, string.Join(",", result.Blockers));
        Assert.IsFalse(result.Value.Replayed);
        var loaded = fixture.Service.LoadLifePath(fixture.Stamp, fixture.Id);
        Assert.IsNotNull(loaded.Value, string.Join(",", loaded.Blockers));
        Assert.AreEqual(before.Id, loaded.Value.Binding.WorkspaceId);
        Assert.AreEqual(2L, loaded.Value.Binding.ContentRevision);
        Assert.AreEqual(2L, loaded.Value.Binding.SavedRevision);
        AssertProfile(fixture.Read(), request.Profile);
        Assert.IsNotNull(fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp, StoryRequest(fixture)).Value);
    }

    [TestMethod]
    public void Raw_profile_XML_replacement_reproduces_the_unsupported_Android_path_and_is_not_rebound()
    {
        using var fixture = new Fixture(checkpoint: true);
        var saved = fixture.Read();
        var request = ProfileRequest(fixture);
        // The old Android Origin edit reaches this generic XML replacement boundary.
        var xml = XDocument.Parse(saved.Document.Content);
        xml.Root!.SetElementValue("concept", "My concept");
        xml.Root.SetElementValue("description", "My description");
        xml.Root.SetElementValue("background", "My background");
        var replacement = saved.Document with { State = saved.Document.State with { Payload = xml.ToString() } };
        Assert.IsTrue(fixture.Store.ReplaceWorkspaceDocument(fixture.Id, saved.ContentRevision, replacement).Success);
        Assert.IsTrue(fixture.Store.SaveCheckpoint(fixture.Id, saved.ContentRevision + 1).Success);
        var loaded = fixture.Service.LoadLifePath(fixture.Stamp, fixture.Id);
        Assert.IsNull(loaded.Value);
        CollectionAssert.Contains(loaded.Blockers.ToArray(), Sr6CreationFoundationBlockers.StaleBinding);
        Assert.IsNull(fixture.Service.ConfirmLifePathProfile(fixture.Stamp, request).Value,
            "The authorized operation cannot repair an already stale or arbitrary XML replacement.");
    }

    [TestMethod]
    public void Profile_and_chapter_edits_retain_authority_history_and_owner_across_restart()
    {
        using var owner = new RequestOwnerContextAccessor(new OwnerScope("profile-owner"));
        using var fixture = new Fixture(owner: owner, checkpoint: true);
        var initial = fixture.Read();
        var firstProfile = ProfileRequest(fixture);
        Assert.IsNotNull(fixture.Service.ConfirmLifePathProfile(fixture.Stamp, firstProfile).Value);
        var chapter = StoryRequest(fixture);
        Assert.IsNotNull(fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp, chapter).Value);
        var before = fixture.Read();
        string chapters = JsonSerializer.Serialize(before.Document.AuxiliaryState.Sr6LifePathPlayerStoryReceipts);
        var heldReview = StoryRequest(fixture, chapter.Chapter with { Text = "Held review" });
        var profile = ProfileRequest(fixture, new("Edited <concept>", "", "Changed background\nSecond paragraph"));
        Assert.IsNotNull(fixture.Service.ConfirmLifePathProfile(fixture.Stamp, profile).Value);
        Assert.IsNull(fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp, heldReview).Value);
        Assert.IsNull(fixture.Service.ProjectLifePathStory(fixture.Stamp, heldReview.Binding).Value);
        Assert.IsNull(fixture.Service.ConfirmLifePathProfile(fixture.Stamp, profile with { OperationId = Guid.NewGuid() }).Value);
        var reopened = new FileWorkspaceStore(fixture.Directory);
        var cold = new Sr6CreationFoundationService(reopened, owner);
        var current = reopened.Get(owner.Current, fixture.Id).Value!;
        var state = cold.LoadLifePath(fixture.Stamp, fixture.Id).Value!;
        AssertProfile(current, profile.Profile);
        Assert.AreEqual(chapters, JsonSerializer.Serialize(current.Document.AuxiliaryState.Sr6LifePathPlayerStoryReceipts));
        Assert.AreEqual(initial.LocalHistory, current.LocalHistory);
        Assert.AreEqual(initial.Id, current.Id);
        Assert.AreEqual(initial.Document.RulesetId, current.Document.RulesetId);
        var oldXml = XDocument.Parse(initial.Document.Content);
        var newXml = XDocument.Parse(current.Document.Content);
        foreach (var field in new[] { "concept", "description", "background" })
        {
            oldXml.Root!.Elements(field).Remove();
            newXml.Root!.Elements(field).Remove();
        }
        Assert.IsTrue(XNode.DeepEquals(oldXml, newXml), "Every nonprofile XML value must survive the edit.");
        var oldBootstrap = initial.Document.AuxiliaryState.CharacterCreationBootstrapBinding!;
        var bootstrap = current.Document.AuxiliaryState.CharacterCreationBootstrapBinding!;
        Assert.AreEqual(Sr6LifePathIntegrity.Digest(oldBootstrap), Sr6LifePathIntegrity.Digest(bootstrap with
        { RawCharacterXmlDigest = oldBootstrap.RawCharacterXmlDigest, BindingDigest = oldBootstrap.BindingDigest }));
        Assert.AreEqual(chapter.Chapter, cold.ProjectLifePathStory(fixture.Stamp, state.Binding).Value!.PlayerChapters.Single().Chapter);
        Assert.IsTrue(cold.ConfirmLifePathProfile(fixture.Stamp, firstProfile).Value!.Replayed);
        Assert.IsTrue(cold.ConfirmLifePathPlayerStory(fixture.Stamp, chapter).Value!.Replayed);
        Assert.AreEqual(4L, fixture.Read().ContentRevision);
        var edit = StoryRequest(fixture, chapter.Chapter with { Text = "Fresh review after profile change" });
        Assert.IsNotNull(cold.ConfirmLifePathPlayerStory(fixture.Stamp, edit).Value);
        Assert.HasCount(2, fixture.Read().Document.AuxiliaryState.Sr6LifePathPlayerStoryReceipts!);
        Assert.HasCount(2, fixture.Read().Document.AuxiliaryState.Sr6LifePathProfileReceipts!);
        Assert.AreEqual(5L, fixture.Read().ContentRevision);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Profile_write_failure_recovers_durable_receipt_without_partial_rebind(bool afterReplace)
    {
        using var fixture = new Fixture(checkpoint: true);
        Assert.IsNotNull(fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp, StoryRequest(fixture)).Value);
        var before = fixture.Read();
        var request = ProfileRequest(fixture);
        fixture.Fault.Stage = afterReplace ? FileWorkspaceStoreFaultStage.AfterTargetReplaced : FileWorkspaceStoreFaultStage.AfterTempFileFlushed;
        var result = fixture.Service.ConfirmLifePathProfile(fixture.Stamp, request);
        Assert.AreEqual(afterReplace, result.Value is not null);
        Assert.AreEqual(1, fixture.Fault.Calls);
        if (!afterReplace) Assert.AreEqual(JsonSerializer.Serialize(before), JsonSerializer.Serialize(fixture.Read()));
        fixture.Fault.Stage = null;
        var cold = new Sr6CreationFoundationService(new FileWorkspaceStore(fixture.Directory), fixture.Owner);
        Assert.AreEqual(afterReplace, cold.ConfirmLifePathProfile(fixture.Stamp, request).Value!.Replayed);
        Assert.AreEqual(3L, fixture.Read().ContentRevision);
        Assert.HasCount(1, fixture.Read().Document.AuxiliaryState.Sr6LifePathProfileReceipts!);
        Assert.HasCount(1, fixture.Read().Document.AuxiliaryState.Sr6LifePathPlayerStoryReceipts!);
        AssertProfile(fixture.Read(), request.Profile);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Profile_competing_with_profile_or_chapter_has_one_winner(bool chapterCompetitor)
    {
        using var fixture = new Fixture(checkpoint: true);
        var request = ProfileRequest(fixture);
        var chapter = StoryRequest(fixture);
        var other = new Sr6CreationFoundationService(new FileWorkspaceStore(fixture.Directory), fixture.Owner);
        var outcomes = await Task.WhenAll(
            Task.Run(() => fixture.Service.ConfirmLifePathProfile(fixture.Stamp, request).Value is not null),
            Task.Run(() => chapterCompetitor ? other.ConfirmLifePathPlayerStory(fixture.Stamp, chapter).Value is not null
                : other.ConfirmLifePathProfile(fixture.Stamp, request with { OperationId = Guid.NewGuid() }).Value is not null));
        Assert.AreEqual(1, outcomes.Count(value => value));
        Assert.AreEqual(2L, fixture.Read().ContentRevision);
        Assert.AreEqual(1, Sr6LifePathIntegrity.ReceiptCount(fixture.Read().Document.AuxiliaryState));
        Assert.IsNotNull(other.LoadLifePath(fixture.Stamp, fixture.Id).Value);
    }

    [TestMethod]
    public void Profile_invalid_consent_revision_owner_operation_and_other_method_do_not_write()
    {
        using var owner = new RequestOwnerContextAccessor(new OwnerScope("profile-owner"));
        using var fixture = new Fixture(owner: owner, checkpoint: true);
        var request = ProfileRequest(fixture);
        foreach (var invalid in new[] {
            request with { ExplicitlyConfirmed = false }, request with { OperationId = Guid.Empty },
            request with { Profile = new(new string('x', 16385), "", "") },
            request with { Binding = request.Binding with { ContentRevision = 2 } },
            request with { Binding = request.Binding with { AuthorityDigest = new string('0', 64) } } })
            Assert.IsNull(fixture.Service.ConfirmLifePathProfile(fixture.Stamp, invalid).Value);
        using var foreignOwner = new RequestOwnerContextAccessor(new OwnerScope("foreign-profile-owner"));
        Assert.IsNull(new Sr6CreationFoundationService(fixture.Store, foreignOwner).ConfirmLifePathProfile(foreignOwner.Capture(), request).Value);
        using var otherMethod = new Fixture(Sr6CharacterCreationBuildMethods.Karma, checkpoint: true);
        Assert.IsNull(otherMethod.Service.ConfirmLifePathProfile(otherMethod.Stamp,
            request with { Binding = request.Binding with { WorkspaceId = otherMethod.Id } }).Value);
        Assert.AreEqual(1L, fixture.Read().ContentRevision);
        var stamp = fixture.Stamp;
        Assert.IsNotNull(fixture.Service.ConfirmLifePathProfile(stamp, request).Value);
        var changed = ProfileRequest(fixture) with { OperationId = request.OperationId };
        CollectionAssert.Contains(fixture.Service.ConfirmLifePathProfile(stamp, changed).Blockers.ToArray(), Sr6CreationFoundationBlockers.OperationConflict);
        var chapter = StoryRequest(fixture) with { OperationId = request.OperationId };
        CollectionAssert.Contains(fixture.Service.ConfirmLifePathPlayerStory(stamp, chapter).Blockers.ToArray(), Sr6CreationFoundationBlockers.OperationConflict);
        owner.Dispose();
        Assert.IsNull(fixture.Service.ConfirmLifePathProfile(stamp, request).Value);
        using var returnedOwner = new RequestOwnerContextAccessor(new OwnerScope("profile-owner"));
        Assert.IsNull(new Sr6CreationFoundationService(fixture.Store, returnedOwner).ConfirmLifePathProfile(stamp, request).Value);
    }

    [TestMethod]
    public void Generic_writes_and_tampered_profile_histories_cannot_authorize_a_rebind()
    {
        using var fixture = new Fixture(checkpoint: true);
        var before = fixture.Read();
        var request = ProfileRequest(fixture);
        Assert.IsTrue(Sr6LifePathRules.TryBuildProfile(before, request, out var document, out _));
        Assert.IsFalse(fixture.Store.ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(fixture.Id,
            before.ContentRevision, before.Document.AuxiliaryStateDigest, document).Success);
        foreach (var (field, value) in new[] { ("concept", "unbound prose"), ("buildmethod", "Karma"),
            ("gameedition", "SR5"), ("settings", "forged"), ("karma", "999"), ("metatype", "Human") })
        {
            var xml = XDocument.Parse(before.Document.Content);
            xml.Root!.SetElementValue(field, value);
            var tampered = before with { Document = before.Document with { State = before.Document.State with { Payload = xml.ToString() } } };
            Assert.IsFalse(Sr6LifePathRules.TryBuildProfile(tampered, request, out _, out _), field);
        }
        Assert.IsNotNull(fixture.Service.ConfirmLifePathProfile(fixture.Stamp, request).Value);
        Assert.IsNotNull(fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp, StoryRequest(fixture)).Value);
        var saved = fixture.Read();
        Assert.IsFalse(fixture.Store.ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(fixture.Id,
            saved.ContentRevision, saved.Document.AuxiliaryStateDigest, before.Document).Success);
        var state = saved.Document.AuxiliaryState;
        Assert.IsFalse(Sr6LifePathIntegrity.IsValidLedger(fixture.Id, saved.ContentRevision, state with { Sr6LifePathProfileReceipts = null }));
        var receipt = state.Sr6LifePathProfileReceipts![0];
        var changed = receipt with { Command = receipt.Command with { Profile = new("forged", "", "") } };
        changed = changed with { ReceiptDigest = Sr6LifePathIntegrity.ProfileReceiptDigest(changed) };
        Assert.IsFalse(Sr6LifePathIntegrity.IsValidLedger(fixture.Id, saved.ContentRevision, state with { Sr6LifePathProfileReceipts = [changed] }));
        var imported = saved with { LocalHistory = new WorkspaceLocalHistory(Guid.NewGuid().ToString("N"), saved.ContentRevision, new string('1', 64)) };
        CollectionAssert.Contains(Sr6LifePathRules.LookupProfile(imported, request)!.Blockers.ToArray(), Sr6CreationFoundationBlockers.OperationConflict);
        Assert.IsFalse(new WorkspaceDocumentAuxiliaryState { Sr6LifePathProfileReceipts = [receipt] }.IsEmpty);
    }

    [TestMethod]
    public void Synthetic_module_receipts_keep_their_original_authority_across_profile_changes()
    {
        using var fixture = new Fixture(checkpoint: true);
        var content = Content();
        var saved = fixture.Read();
        var first = Request(saved, content);
        saved = Accept(saved, first, content);
        var profile = new Sr6LifePathProfileConfirmRequest(Sr6LifePathRules.Load(saved, content).Value!.Binding,
            new("Personal concept", "Personal description", "Personal background"), Guid.NewGuid(), true);
        Assert.IsTrue(Sr6LifePathRules.TryBuildProfile(saved, profile, content, out var document, out var receipt));
        saved = saved with { Document = document, ContentRevision = receipt.CommittedContentRevision, SavedRevision = receipt.CommittedContentRevision };
        var next = Request(saved, content);
        saved = Roundtrip(fixture.Directory, Accept(saved, next, content));
        Assert.IsTrue(Sr6LifePathRules.Lookup(saved, first, content)!.Value!.Replayed);
        Assert.IsTrue(Sr6LifePathRules.LookupProfile(saved, profile, content)!.Value!.Replayed);
        Assert.HasCount(2, Sr6LifePathRules.ProjectStory(saved, Sr6LifePathRules.Load(saved, content).Value!.Binding, content).Value!.Chapters);
        Assert.IsNull(Sr6LifePathRules.Load(saved).Value, "Synthetic options remain unavailable in production.");
    }

    private static Sr6LifePathProfileConfirmRequest ProfileRequest(Fixture fixture, Sr6LifePathProfile? profile = null)
        => new(fixture.Service.LoadLifePath(fixture.Stamp, fixture.Id).Value!.Binding,
            profile ?? new("My concept", "My description", "My background"), Guid.NewGuid(), true);

    private static void AssertProfile(WorkspaceStoredDocument saved, Sr6LifePathProfile profile)
    {
        var root = XDocument.Parse(saved.Document.Content).Root!;
        Assert.AreEqual(profile.Concept, root.Element("concept")?.Value);
        Assert.AreEqual(profile.Description, root.Element("description")?.Value);
        Assert.AreEqual(profile.Background, root.Element("background")?.Value);
        Assert.AreEqual(saved.ContentRevision, saved.SavedRevision);
    }
}
