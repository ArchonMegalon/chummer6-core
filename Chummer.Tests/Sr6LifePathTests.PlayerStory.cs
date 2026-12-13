using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Workspaces;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class Sr6LifePathTests
{
    [TestMethod]
    public void Player_story_review_commit_edit_and_cold_reopen_work_without_a_module_catalog()
    {
        using var fixture = new Fixture();
        var before = fixture.Read();
        var first = StoryRequest(fixture);
        Assert.AreEqual(before.ContentRevision, fixture.Read().ContentRevision, "Review must not write.");
        Assert.HasCount(0, fixture.Service.ProjectLifePathStory(fixture.Stamp, first.Binding).Value!.PlayerChapters);
        var committed = fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp, first);
        Assert.IsNotNull(committed.Value, string.Join(",", committed.Blockers));
        Assert.IsFalse(committed.Value.Replayed);
        var cold = new Sr6CreationFoundationService(new FileWorkspaceStore(fixture.Directory), fixture.Owner);
        var state = cold.LoadLifePath(fixture.Stamp, fixture.Id).Value!;
        var story = cold.ProjectLifePathStory(fixture.Stamp, state.Binding).Value!;
        Assert.AreEqual(first.Chapter, story.PlayerChapters.Single().Chapter);
        Assert.AreEqual(committed.Value.Receipt.ReceiptDigest, story.PlayerChapters.Single().ReceiptDigest);
        Assert.AreEqual(2L, story.PlayerChapters.Single().AcceptedRevision);
        Assert.HasCount(0, story.Chapters, "Player prose must never become admitted module facts.");
        Assert.HasCount(0, state.Options);
        Assert.IsNull(state.Content);
        CollectionAssert.Contains(story.Blockers.ToArray(), Sr6LifePathBlockers.ContentUnavailable);
        Assert.IsTrue(cold.ConfirmLifePathPlayerStory(fixture.Stamp, first).Value!.Replayed);
        Assert.AreEqual(2L, fixture.Read().ContentRevision);
        var edit = StoryRequest(fixture, first.Chapter with { Text = "Player revision\nStill my own story." });
        Assert.IsNotNull(cold.ConfirmLifePathPlayerStory(fixture.Stamp, edit).Value);
        var second = StoryRequest(fixture, new("player-chapter-b", "A new friend", "A player-invented memory."));
        Assert.IsNotNull(cold.ConfirmLifePathPlayerStory(fixture.Stamp, second).Value);
        var reopened = fixture.Read();
        var latest = cold.ProjectLifePathStory(fixture.Stamp, cold.LoadLifePath(fixture.Stamp, fixture.Id).Value!.Binding).Value!;
        CollectionAssert.AreEqual(new[] { edit.Chapter, second.Chapter }, latest.PlayerChapters.Select(c => c.Chapter).ToArray());
        Assert.HasCount(3, reopened.Document.AuxiliaryState.Sr6LifePathPlayerStoryReceipts!);
        Assert.IsTrue(cold.ConfirmLifePathPlayerStory(fixture.Stamp, first).Value!.Replayed);
        Assert.AreEqual(4L, reopened.ContentRevision);
        Assert.AreEqual(reopened.ContentRevision, reopened.SavedRevision);
        Assert.AreEqual(before.Document.Content, reopened.Document.Content, "Story commits do not grant mechanics or finalize.");
        Assert.IsNull(reopened.Document.AuxiliaryState.Sr6LifePathReceipts);
        Assert.IsNull(cold.Load(fixture.Stamp, fixture.Id).Value, "Life Path cannot enter Priority/Point Buy.");
        Assert.IsFalse(new WorkspaceDocumentAuxiliaryState { Sr6LifePathPlayerStoryReceipts = reopened.Document.AuxiliaryState.Sr6LifePathPlayerStoryReceipts }.IsEmpty);
    }

    [TestMethod]
    public void Cancelling_a_replacement_keeps_the_accepted_chapter_until_explicit_confirmation()
    {
        using var fixture = new Fixture();
        var first = StoryRequest(fixture);
        Assert.IsNotNull(fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp, first).Value);
        var accepted = fixture.Read();
        var replacement = StoryRequest(fixture, first.Chapter with { Title = "Revised title", Text = "Revised player prose" });
        Assert.IsNull(fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp,
            replacement with { ExplicitlyConfirmed = false }).Value);

        var cold = new Sr6CreationFoundationService(new FileWorkspaceStore(fixture.Directory), fixture.Owner);
        var state = cold.LoadLifePath(fixture.Stamp, fixture.Id).Value!;
        Assert.AreEqual(accepted.ContentRevision, state.Binding.ContentRevision);
        Assert.AreEqual(accepted.Document.AuxiliaryStateDigest, fixture.Read().Document.AuxiliaryStateDigest);
        Assert.AreEqual(first.Chapter, cold.ProjectLifePathStory(fixture.Stamp, state.Binding).Value!.PlayerChapters.Single().Chapter);

        using var other = new Fixture();
        Assert.IsNull(other.Service.ConfirmLifePathPlayerStory(other.Stamp,
            replacement with { Binding = other.Service.LoadLifePath(other.Stamp, other.Id).Value!.Binding }).Value);
        Assert.AreEqual(1L, other.Read().ContentRevision);
        Assert.IsNotNull(cold.ConfirmLifePathPlayerStory(fixture.Stamp, replacement).Value);
        state = cold.LoadLifePath(fixture.Stamp, fixture.Id).Value!;
        Assert.AreEqual(replacement.Chapter, cold.ProjectLifePathStory(fixture.Stamp, state.Binding).Value!.PlayerChapters.Single().Chapter);
        var receipts = fixture.Read().Document.AuxiliaryState.Sr6LifePathPlayerStoryReceipts!;
        Assert.HasCount(2, receipts);
        Assert.AreEqual(first.Chapter, receipts[0].Command.Chapter);
        Assert.AreEqual(accepted.Document.Content, fixture.Read().Document.Content);
    }

    [TestMethod]
    public void Serialized_player_story_and_profile_keep_their_workspace_and_import_replay_boundary()
    {
        using var fixture = new Fixture(checkpoint: true);
        var profile = ProfileRequest(fixture);
        Assert.IsNotNull(fixture.Service.ConfirmLifePathProfile(fixture.Stamp, profile).Value);
        var first = StoryRequest(fixture);
        Assert.IsNotNull(fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp, first).Value);
        var replacement = StoryRequest(fixture, first.Chapter with { Text = "Portable player prose\nSecond paragraph" });
        Assert.IsNotNull(fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp, replacement).Value);

        var exported = fixture.Read();
        var imported = Roundtrip(fixture.Directory, exported) with
        {
            LocalHistory = new WorkspaceLocalHistory(Guid.NewGuid().ToString("N"), exported.ContentRevision, new string('1', 64))
        };
        Assert.AreEqual(exported.Document.AuxiliaryStateDigest, imported.Document.AuxiliaryStateDigest);
        var state = Sr6LifePathRules.Load(imported).Value!;
        var story = Sr6LifePathRules.ProjectStory(imported, state.Binding).Value!;
        Assert.AreEqual(fixture.Id, story.WorkspaceId);
        Assert.AreEqual(replacement.Chapter, story.PlayerChapters.Single().Chapter);
        Assert.HasCount(0, story.Chapters);
        AssertProfile(imported, profile.Profile);
        Assert.IsNull(Sr6LifePathRules.LookupPlayerStory(imported, first)!.Value);
        Assert.IsNull(Sr6LifePathRules.LookupPlayerStory(imported, replacement)!.Value);
        Assert.IsNull(Sr6LifePathRules.LookupProfile(imported, profile)!.Value);
        Assert.IsNull(Sr6LifePathRules.Load(imported with { Id = new CharacterWorkspaceId(Guid.NewGuid().ToString("N")) }).Value);
        Assert.IsFalse(Sr6LifePathIntegrity.IsValidLedger(fixture.Id, imported.ContentRevision,
            imported.Document.AuxiliaryState with { Sr6LifePathPlayerStoryReceipts = null }));

        var fresh = StoryRequest(imported, content: null);
        Assert.IsTrue(Sr6LifePathRules.TryBuildPlayerStory(imported, fresh, out var document, out var receipt));
        Assert.AreEqual(exported.ContentRevision + 1, receipt.CommittedContentRevision);
        Assert.AreEqual(exported.Document.Content, document.Content);
        Assert.HasCount(3, document.AuxiliaryState.Sr6LifePathPlayerStoryReceipts!);
    }

    [TestMethod]
    public void Player_story_requires_exact_review_consent_revision_and_operation_identity()
    {
        using var fixture = new Fixture();
        var request = StoryRequest(fixture);
        foreach (var invalid in new[]
        {
            request with { ExplicitlyConfirmed = false }, request with { OperationId = Guid.Empty },
            request with { PreviewDigest = "sha256:" + new string('0', 64) },
            request with { Chapter = request.Chapter with { Text = "Changed after review" } },
            request with { Binding = request.Binding with { ContentRevision = 2 } },
            request with { Binding = request.Binding with { AuthorityDigest = "sha256:" + new string('0', 64) } }
        }) Assert.IsNull(fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp, invalid).Value);
        foreach (var invalid in new[]
        {
            request.Chapter with { ChapterId = "" }, request.Chapter with { Title = " " },
            request.Chapter with { Text = "" }, request.Chapter with { Text = new string('x', 16385) }
        }) Assert.IsNull(fixture.Service.PreviewLifePathPlayerStory(fixture.Stamp, request.Binding, invalid).Value);
        Assert.AreEqual(1L, fixture.Read().ContentRevision);
        Assert.IsNotNull(fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp, request).Value);
        Assert.IsNull(fixture.Service.ProjectLifePathStory(fixture.Stamp, request.Binding).Value);
        Assert.IsNull(fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp, request with { OperationId = Guid.NewGuid() }).Value);
        var conflict = StoryRequest(fixture, request.Chapter with { Text = "New review" }) with { OperationId = request.OperationId };
        CollectionAssert.Contains(fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp, conflict).Blockers.ToArray(),
            Sr6CreationFoundationBlockers.OperationConflict);
        Assert.AreEqual(2L, fixture.Read().ContentRevision);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Player_story_write_failure_recovers_durable_receipt_or_retries_same_request(bool afterReplace)
    {
        using var fixture = new Fixture();
        var request = StoryRequest(fixture);
        fixture.Fault.Stage = afterReplace ? FileWorkspaceStoreFaultStage.AfterTargetReplaced : FileWorkspaceStoreFaultStage.AfterTempFileFlushed;
        var result = fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp, request);
        Assert.AreEqual(afterReplace, result.Value is not null);
        Assert.AreEqual(1, fixture.Fault.Calls, "Recovery must not repeat a write.");
        fixture.Fault.Stage = null;
        var cold = new Sr6CreationFoundationService(new FileWorkspaceStore(fixture.Directory), fixture.Owner);
        Assert.AreEqual(afterReplace, cold.ConfirmLifePathPlayerStory(fixture.Stamp, request).Value!.Replayed);
        Assert.AreEqual(2L, fixture.Read().ContentRevision);
        Assert.HasCount(1, fixture.Read().Document.AuxiliaryState.Sr6LifePathPlayerStoryReceipts!);
    }

    [TestMethod]
    public async Task Competing_player_story_confirmations_have_one_winner()
    {
        using var fixture = new Fixture();
        var request = StoryRequest(fixture);
        var competitor = request with { OperationId = Guid.NewGuid() };
        var other = new Sr6CreationFoundationService(new FileWorkspaceStore(fixture.Directory), fixture.Owner);
        var results = await Task.WhenAll(Task.Run(() => fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp, request)),
            Task.Run(() => other.ConfirmLifePathPlayerStory(fixture.Stamp, competitor)));
        Assert.AreEqual(1, results.Count(r => r.Value is not null));
        Assert.AreEqual(2L, fixture.Read().ContentRevision);
        Assert.HasCount(1, fixture.Read().Document.AuxiliaryState.Sr6LifePathPlayerStoryReceipts!);
    }

    [TestMethod]
    public void Player_story_owner_switch_and_foreign_workspace_are_rejected()
    {
        using var owner = new RequestOwnerContextAccessor(new OwnerScope("sr6-story-owner"));
        using var other = new RequestOwnerContextAccessor(new OwnerScope("sr6-story-other"));
        using var fixture = new Fixture(owner: owner);
        var stamp = fixture.Stamp;
        var request = StoryRequest(fixture);
        var foreign = new Sr6CreationFoundationService(fixture.Store, other);
        Assert.IsNull(foreign.PreviewLifePathPlayerStory(other.Capture(), request.Binding, request.Chapter).Value);
        Assert.IsNull(foreign.ConfirmLifePathPlayerStory(other.Capture(), request).Value);
        Assert.IsNotNull(fixture.Service.ConfirmLifePathPlayerStory(stamp, request).Value);
        Assert.IsNull(foreign.ProjectLifePathStory(other.Capture(), fixture.Service.LoadLifePath(stamp, fixture.Id).Value!.Binding).Value);
        owner.Dispose();
        Assert.IsNull(fixture.Service.PreviewLifePathPlayerStory(stamp, request.Binding, request.Chapter).Value);
        Assert.IsNull(fixture.Service.ConfirmLifePathPlayerStory(stamp, request).Value);
    }

    [TestMethod]
    public void Generic_writes_cannot_inject_or_remove_player_story_and_imported_operations_cannot_replay()
    {
        using var fixture = new Fixture();
        var before = fixture.Read();
        var request = StoryRequest(fixture);
        Assert.IsTrue(Sr6LifePathRules.TryBuildPlayerStory(before, request, out var candidate, out _));
        Assert.IsFalse(fixture.Store.ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(fixture.Id,
            before.ContentRevision, before.Document.AuxiliaryStateDigest, candidate).Success);
        Assert.IsNotNull(fixture.Service.ConfirmLifePathPlayerStory(fixture.Stamp, request).Value);
        var saved = fixture.Read();
        Assert.IsFalse(fixture.Store.ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(fixture.Id,
            saved.ContentRevision, saved.Document.AuxiliaryStateDigest, before.Document).Success);
        var imported = saved with { LocalHistory = new WorkspaceLocalHistory(Guid.NewGuid().ToString("N"), saved.ContentRevision, new string('1', 64)) };
        CollectionAssert.Contains(Sr6LifePathRules.LookupPlayerStory(imported, request)!.Blockers.ToArray(), Sr6CreationFoundationBlockers.OperationConflict);
        var receipt = saved.Document.AuxiliaryState.Sr6LifePathPlayerStoryReceipts![0];
        var tampered = saved.Document.AuxiliaryState with
        {
            Sr6LifePathPlayerStoryReceipts = [receipt with { Command = receipt.Command with { Chapter = request.Chapter with { Text = "Tampered" } } }]
        };
        Assert.IsFalse(Sr6LifePathIntegrity.IsValidLedger(fixture.Id, saved.ContentRevision, tampered));
        Assert.IsFalse(Sr6LifePathIntegrity.IsValidLedger(fixture.Id, saved.ContentRevision, saved.Document.AuxiliaryState with { Sr6LifePathPlayerStoryReceipts = [] }));
    }

    [TestMethod]
    public void Synthetic_module_and_player_story_histories_interleave_without_mixing_authority()
    {
        using var fixture = new Fixture();
        var content = Content();
        var saved = fixture.Read();
        var first = Request(saved, content);
        saved = Accept(saved, first, content);
        var story = StoryRequest(saved, content);
        Assert.IsNull(Sr6LifePathRules.LookupPlayerStory(saved, story, content));
        Assert.IsNotNull(Sr6LifePathRules.LookupPlayerStory(saved, story with { OperationId = first.OperationId }, content));
        Assert.IsTrue(Sr6LifePathRules.TryBuildPlayerStory(saved, story, content, out var document, out var receipt));
        saved = saved with { Document = document, ContentRevision = receipt.CommittedContentRevision, SavedRevision = receipt.CommittedContentRevision };
        var second = Request(saved, content);
        Assert.IsNotNull(Sr6LifePathRules.Lookup(saved, second with { OperationId = story.OperationId }, content));
        saved = Accept(saved, second, content);
        saved = Roundtrip(fixture.Directory, saved);
        var state = Sr6LifePathRules.Load(saved, content).Value!;
        var projection = Sr6LifePathRules.ProjectStory(saved, state.Binding, content).Value!;
        Assert.HasCount(2, projection.Chapters);
        Assert.AreEqual(story.Chapter, projection.PlayerChapters.Single().Chapter);
        Assert.IsTrue(Sr6LifePathRules.Lookup(saved, first, content)!.Value!.Replayed);
        Assert.IsTrue(Sr6LifePathRules.LookupPlayerStory(saved, story, content)!.Value!.Replayed);
        Assert.AreEqual(4L, saved.ContentRevision);
        Assert.IsNull(Sr6LifePathRules.Load(saved).Value, "Synthetic content never becomes production authority.");
    }

    private static Sr6LifePathPlayerStoryConfirmRequest StoryRequest(Fixture fixture, Sr6LifePathPlayerChapter? chapter = null)
    {
        var state = fixture.Service.LoadLifePath(fixture.Stamp, fixture.Id).Value!;
        var preview = fixture.Service.PreviewLifePathPlayerStory(fixture.Stamp, state.Binding,
            chapter ?? new("player-chapter-a", "My childhood", "I remember my first friend.\nThis is player-authored prose.")).Value!;
        Assert.IsNotNull(preview);
        return new(preview.Binding, preview.Chapter, preview.PreviewDigest, Guid.NewGuid(), true);
    }

    private static Sr6LifePathPlayerStoryConfirmRequest StoryRequest(WorkspaceStoredDocument saved, Sr6LifePathContent? content)
    {
        var binding = Sr6LifePathRules.Load(saved, content).Value!.Binding;
        var preview = Sr6LifePathRules.PreviewPlayerStory(saved, binding, new("player-a", "Player title", "Player prose"), content).Value!;
        return new(binding, preview.Chapter, preview.PreviewDigest, Guid.NewGuid(), true);
    }

    private sealed class StoryWriteFault : IFileWorkspaceStoreFaultInjector
    {
        public FileWorkspaceStoreFaultStage? Stage { get; set; }
        public int Calls { get; private set; }
        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        {
            if (stage != Stage) return;
            Calls++;
            throw new IOException("Injected player story write failure.");
        }
    }
}
