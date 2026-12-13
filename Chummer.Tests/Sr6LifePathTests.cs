using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Hosting;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed partial class Sr6LifePathTests
{
    [TestMethod]
    public void Production_reports_missing_content_after_real_file_reopen_and_never_accepts_fixture_choices()
    {
        using var fixture = new Fixture();
        var saved = fixture.Read();
        var state = fixture.Service.LoadLifePath(fixture.Stamp, fixture.Id).Value!;
        CollectionAssert.Contains(state.Blockers.ToArray(), Sr6LifePathBlockers.ContentUnavailable);
        Assert.HasCount(0, state.Options);
        Assert.IsNull(state.Content);
        StringAssert.Contains(state.RequiredContent!, "pp32–49");
        var story = fixture.Service.ProjectLifePathStory(fixture.Stamp, state.Binding).Value!;
        Assert.HasCount(0, story.Chapters);
        CollectionAssert.Contains(story.Blockers.ToArray(), Sr6LifePathBlockers.ContentUnavailable);
        var selection = Content().Chapters[0][0].Selection;
        CollectionAssert.Contains(fixture.Service.PreviewLifePath(fixture.Stamp, state.Binding, selection).Blockers.ToArray(),
            Sr6LifePathBlockers.ContentUnavailable);
        var request = Request(saved, Content());
        CollectionAssert.Contains(fixture.Service.ConfirmLifePath(fixture.Stamp, request).Blockers.ToArray(),
            Sr6LifePathBlockers.ContentUnavailable);
        Assert.IsTrue(fixture.Store.SaveCheckpoint(fixture.Id, saved.ContentRevision).Success);
        var cold = new Sr6CreationFoundationService(new FileWorkspaceStore(fixture.Directory), fixture.Owner);
        Assert.AreEqual(Sr6LifePathBlockers.ContentUnavailable, cold.LoadLifePath(fixture.Stamp, fixture.Id).Value!.Blockers.Single());
        Assert.AreEqual(saved.ContentRevision, fixture.Read().ContentRevision);
        Assert.AreEqual(saved.Document.Content, fixture.Read().Document.Content);
        Assert.IsNull(fixture.Read().Document.AuxiliaryState.Sr6LifePathReceipts);
    }

    [TestMethod]
    public void Synthetic_receipts_roundtrip_as_character_owned_chapters_and_replay_without_another_write()
    {
        using var fixture = new Fixture();
        var content = Content();
        var initial = fixture.Read();
        var first = Request(initial, content);
        var saved = Accept(initial, first, content);
        // Fixture serialization only: no synthetic content is admitted by the production store.
        saved = Roundtrip(fixture.Directory, saved);
        var state = Sr6LifePathRules.Load(saved, content).Value!;
        var story = Sr6LifePathRules.ProjectStory(saved, state.Binding, content).Value!;
        Assert.HasCount(1, story.Chapters);
        Assert.AreEqual("fixture-fact-a", story.Chapters[0].Facts.Single().FactId);
        Assert.AreEqual(content.Identity, story.Chapters[0].Content);
        Assert.AreEqual(first.Selection, story.Chapters[0].Selection);
        Assert.AreEqual(initial.Document.Content, saved.Document.Content);
        Assert.IsTrue(Sr6LifePathRules.Lookup(saved, first, content)!.Value!.Replayed);
        Assert.IsFalse(Sr6LifePathRules.TryBuild(saved, first, content, out _, out _));
        var second = Request(saved, content);
        saved = Roundtrip(fixture.Directory, Accept(saved, second, content));
        state = Sr6LifePathRules.Load(saved, content).Value!;
        story = Sr6LifePathRules.ProjectStory(saved, state.Binding, content).Value!;
        CollectionAssert.AreEqual(new[] { "fixture-chapter-a", "fixture-chapter-b" }, story.Chapters.Select(c => c.Selection.ChapterId).ToArray());
        Assert.IsTrue(Sr6LifePathRules.Lookup(saved, first, content)!.Value!.Replayed);
        Assert.HasCount(0, state.Options);
        Assert.AreEqual(3L, saved.ContentRevision);
        Assert.AreEqual(saved.ContentRevision, saved.SavedRevision);
        Assert.IsNull(Sr6LifePathRules.Load(saved).Value, "Synthetic history cannot enter production admission.");
    }

    [TestMethod]
    public void Review_confirmation_revision_order_and_operation_identity_are_required()
    {
        using var fixture = new Fixture();
        var content = Content();
        var saved = fixture.Read();
        var request = Request(saved, content);
        foreach (var invalid in new[]
        {
            request with { ExplicitlyConfirmed = false }, request with { OperationId = Guid.Empty },
            request with { PreviewDigest = "sha256:" + new string('0', 64) },
            request with { Binding = request.Binding with { ContentRevision = 2 } },
            request with { Selection = content.Chapters[1][0].Selection },
            request with { Selection = request.Selection with { OptionVersion = "unknown-version" } }
        }) Assert.IsFalse(Sr6LifePathRules.TryBuild(saved, invalid, content, out _, out _));
        var committed = Accept(saved, request, content);
        Assert.IsFalse(Sr6LifePathRules.TryBuild(committed, request with { OperationId = Guid.NewGuid() }, content, out _, out _));
        var conflicting = Request(committed, content) with { OperationId = request.OperationId };
        CollectionAssert.Contains(Sr6LifePathRules.Lookup(committed, conflicting, content)!.Blockers.ToArray(),
            Sr6CreationFoundationBlockers.OperationConflict);
        Assert.IsNull(Sr6LifePathRules.ProjectStory(committed, request.Binding, content).Value);
    }

    [TestMethod]
    public void Source_version_hash_and_frozen_amends_drift_invalidate_review_and_retained_history()
    {
        using var fixture = new Fixture();
        var content = Content();
        var saved = fixture.Read();
        var request = Request(saved, content);
        var accepted = Accept(saved, request, content);
        foreach (var identity in new[]
        {
            content.Identity with { CatalogVersion = "2" }, content.Identity with { SourceVersion = "2" },
            content.Identity with { SourceId = "different-source" }, content.Identity with { SourceSha256 = new string('2', 64) },
            content.Identity with { FrozenAmendsDigest = Sr6LifePathIntegrity.Digest(new[] { "fixture-amend" }) },
            content.Identity with { RulesetId = "sr5" }
        })
        {
            var changed = content with { Identity = identity };
            Assert.IsFalse(Sr6LifePathRules.TryBuild(saved, request, changed, out _, out _));
            Assert.IsNull(Sr6LifePathRules.Load(accepted, changed).Value);
        }
    }

    [TestMethod]
    public void Rehashed_story_facts_do_not_become_source_authority()
    {
        using var fixture = new Fixture();
        var content = Content();
        var saved = Accept(fixture.Read(), Request(fixture.Read(), content), content);
        var receipt = saved.Document.AuxiliaryState.Sr6LifePathReceipts!.Single();
        var preview = receipt.Preview with { Option = receipt.Preview.Option with { Facts = [new("invented", "invented")] } };
        preview = preview with { PreviewDigest = Sr6LifePathIntegrity.PreviewDigest(preview) };
        receipt = receipt with { Preview = preview, Command = receipt.Command with { PreviewDigest = preview.PreviewDigest } };
        receipt = receipt with { ReceiptDigest = Sr6LifePathIntegrity.ReceiptDigest(receipt) };
        var state = saved.Document.AuxiliaryState with { Sr6LifePathReceipts = [receipt] };
        Assert.IsTrue(Sr6LifePathIntegrity.IsValidLedger(saved.Id, saved.ContentRevision, state));
        saved = saved with { Document = saved.Document with { State = saved.Document.State with { AuxiliaryState = state } } };
        Assert.IsNull(Sr6LifePathRules.Load(saved, content).Value);
    }

    [TestMethod]
    public void Generic_file_writer_cannot_inject_receipts_and_imported_operations_cannot_replay()
    {
        using var fixture = new Fixture();
        var content = Content();
        var before = fixture.Read();
        var request = Request(before, content);
        var accepted = Accept(before, request, content);
        Assert.IsFalse(fixture.Store.ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(fixture.Id,
            before.ContentRevision, before.Document.AuxiliaryStateDigest, accepted.Document).Success);
        var imported = accepted with { LocalHistory = new WorkspaceLocalHistory(Guid.NewGuid().ToString("N"),
            accepted.ContentRevision, new string('1', 64)) };
        CollectionAssert.Contains(Sr6LifePathRules.Lookup(imported, request, content)!.Blockers.ToArray(),
            Sr6CreationFoundationBlockers.OperationConflict);
        Assert.IsFalse(new WorkspaceDocumentAuxiliaryState { Sr6LifePathReceipts = [accepted.Document.AuxiliaryState.Sr6LifePathReceipts![0]] }.IsEmpty);
    }

    [TestMethod]
    public void Owner_switch_and_foreign_workspace_are_rejected()
    {
        using var owner = new RequestOwnerContextAccessor(new OwnerScope("sr6-life-path-owner"));
        using var other = new RequestOwnerContextAccessor(new OwnerScope("sr6-life-path-other"));
        using var fixture = new Fixture(owner: owner);
        var stamp = fixture.Stamp;
        var request = Request(fixture.Read(), Content());
        var foreign = new Sr6CreationFoundationService(fixture.Store, other);
        Assert.IsNull(foreign.LoadLifePath(other.Capture(), fixture.Id).Value);
        Assert.IsNull(foreign.PreviewLifePath(other.Capture(), request.Binding, request.Selection).Value);
        Assert.IsNull(foreign.ProjectLifePathStory(other.Capture(), request.Binding).Value);
        Assert.IsNull(foreign.ConfirmLifePath(other.Capture(), request).Value);
        owner.Dispose();
        Assert.IsNull(fixture.Service.LoadLifePath(stamp, fixture.Id).Value);
        Assert.IsNull(fixture.Service.ConfirmLifePath(stamp, request).Value);
    }

    [TestMethod]
    [DataRow(Sr6CharacterCreationBuildMethods.Priority)]
    [DataRow(Sr6CharacterCreationBuildMethods.SumToTen)]
    [DataRow(Sr6CharacterCreationBuildMethods.PointBuy)]
    [DataRow(Sr6CharacterCreationBuildMethods.Karma)]
    public void Other_methods_never_enter_life_path(string method)
    {
        using var fixture = new Fixture(method);
        Assert.IsNull(fixture.Service.LoadLifePath(fixture.Stamp, fixture.Id).Value);
    }

    [TestMethod]
    public void Preview_and_projection_detach_mutable_content_arrays()
    {
        using var fixture = new Fixture();
        var content = Content();
        var before = fixture.Read();
        var request = Request(before, content);
        var accepted = Accept(before, request, content);
        var state = Sr6LifePathRules.Load(accepted, content).Value!;
        var story = Sr6LifePathRules.ProjectStory(accepted, state.Binding, content).Value!;
        ((Sr6LifePathStoryFact[])story.Chapters[0].Facts)[0] = new("forged", "forged");
        Assert.AreEqual("fixture-fact-a", accepted.Document.AuxiliaryState.Sr6LifePathReceipts![0].Preview.Option.Facts[0].FactId);
        ((Sr6LifePathStoryFact[])content.Chapters[0][0].Facts)[0] = new("changed-source", "changed-source");
        Assert.AreEqual("fixture-fact-a", accepted.Document.AuxiliaryState.Sr6LifePathReceipts![0].Preview.Option.Facts[0].FactId);
        Assert.IsNull(Sr6LifePathRules.Load(accepted, content).Value);
    }

    private static Sr6LifePathContent Content() => new(
        new("sr6", "fixture-only", "1", "fixture-source", "1", new string('1', 64), Sr6LifePathIntegrity.Digest(Array.Empty<string>())),
        new[] { "a", "b" }.Select(id => (IReadOnlyList<Sr6LifePathOption>)new[] {
            new Sr6LifePathOption(new("fixture-chapter-" + id, "fixture-option-" + id, "1"), "Fixture " + id,
                ["fixture-source:p1"], new[] { new Sr6LifePathStoryFact("fixture-fact-" + id, "Synthetic fact " + id) }) }).ToArray());

    private static Sr6LifePathConfirmRequest Request(WorkspaceStoredDocument saved, Sr6LifePathContent content)
    {
        var state = Sr6LifePathRules.Load(saved, content).Value!;
        var preview = Sr6LifePathRules.Preview(saved, state.Binding, state.Options[0].Selection, content).Value!;
        return new(state.Binding, preview.Option.Selection, preview.PreviewDigest, Guid.NewGuid(), true);
    }

    private static WorkspaceStoredDocument Accept(WorkspaceStoredDocument saved, Sr6LifePathConfirmRequest request, Sr6LifePathContent content)
    {
        Assert.IsTrue(Sr6LifePathRules.TryBuild(saved, request, content, out var document, out var receipt));
        return saved with { Document = document, ContentRevision = receipt.CommittedContentRevision, SavedRevision = receipt.CommittedContentRevision };
    }

    private static WorkspaceStoredDocument Roundtrip(string directory, WorkspaceStoredDocument saved)
    {
        string path = Path.Combine(directory, "synthetic-life-path-state.json");
        File.WriteAllText(path, WorkspaceDocumentAuxiliaryStateJsonConverter.CaptureAuxiliaryState(saved.Document.AuxiliaryState).GetRawText());
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        var state = WorkspaceDocumentAuxiliaryStateJsonConverter.RestoreAuxiliaryState(json.RootElement);
        return saved with { Document = saved.Document with { State = saved.Document.State with { AuxiliaryState = state } } };
    }

    private sealed class RejectSr5 : ICharacterSourceDataResolver
    {
        public ICharacterSourceDataContext? TryCreateContext(string xml) => throw new AssertFailedException("SR5 content is not SR6 authority.");
    }

    private sealed class Fixture : IDisposable
    {
        public string Directory { get; } = Path.Combine(Path.GetTempPath(), "chummer-sr6-life-path-" + Guid.NewGuid().ToString("N"));
        public FileWorkspaceStore Store { get; }
        public StoryWriteFault Fault { get; } = new();
        public IOwnerContextLeaseAccessor Owner { get; }
        public OwnerContextStamp Stamp => Owner.Capture();
        public CharacterWorkspaceId Id { get; }
        public Sr6CreationFoundationService Service { get; }
        public Fixture(string method = Sr6CharacterCreationBuildMethods.LifePath, IOwnerContextLeaseAccessor? owner = null,
            bool checkpoint = false)
        {
            Owner = owner ?? new LocalOwnerContextAccessor();
            Store = new FileWorkspaceStore(Directory, Fault);
            var queries = new XmlCharacterFileQueries(new CharacterFileService());
            var codec = new Sr6WorkspaceCodec(queries, new XmlCharacterSectionQueries(new CharacterSectionService()),
                new XmlCharacterMetadataCommands(new CharacterFileService()));
            var bootstrap = new CharacterCreationBootstrapService(Store, new RulesetWorkspaceCodecResolver([codec]), queries,
                new RejectSr5(), rulesetBootstrapProviders: [new Sr6CharacterCreationBootstrapProvider()]);
            Assert.IsTrue(Sr6CharacterCreationBootstrapProfiles.TryResolveCanonicalSettingsProfileId(method, out var profile));
            var created = new OwnerBoundCharacterCreationBootstrapService(bootstrap, Owner).Create(Stamp,
                new(CharacterCreationBootstrapSchemas.RequestV1, CharacterCreationBootstrapStages.AwaitingFoundationSelection,
                    RulesetDefaults.Sr6, "Life Path fixture", "Fixture", method, profile));
            Assert.IsNotNull(created.Value, string.Join(",", created.Blockers));
            Id = created.Value.WorkspaceId;
            Service = new(Store, Owner);
            if (checkpoint)
                Assert.IsTrue((Owner.Current.IsLocalSingleUser ? Store.SaveCheckpoint(Id, 1) : Store.SaveCheckpoint(Owner.Current, Id, 1)).Success);
        }
        public WorkspaceStoredDocument Read() => Owner.Current.IsLocalSingleUser ? Store.Get(Id).Value! : Store.Get(Owner.Current, Id).Value!;
        public void Dispose() { if (System.IO.Directory.Exists(Directory)) System.IO.Directory.Delete(Directory, true); }
    }
}
