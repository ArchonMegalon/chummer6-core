using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;

namespace Chummer.Rulesets.Sr6;

/// <summary>Source admission and retained story choices, not a character-effect or finalization engine.</summary>
public static partial class Sr6LifePathRules
{
    public const string RequiredContent = "Admit a versioned SR6 Schattenkompendium Life Path catalog (2022, printed pp32–49), "
        + "ISBN 978-3-96928-057-7; source anchor sr6_schattenkompendium_2022:p32-49; "
        + "PDF SHA-256 fe4e5b69c6ea721bc59c26ceec084f40d3f29f84671e2ea3ad17482bf9e236fa; "
        + "with canonical chapter/option IDs, source hashes and anchors, frozen amends, and reviewed facts/eligibility. "
        + "The source summary and SR5 Life Modules are not an executable SR6 catalog.";

    // No reviewed Life Path option pack is present. Never accept caller-supplied catalogs as authority.
    private static Sr6LifePathContent? AdmittedContent => null;

    public static CharacterCreationFoundationResult<Sr6LifePathState> Load(WorkspaceStoredDocument saved)
        => Load(saved, AdmittedContent);

    internal static CharacterCreationFoundationResult<Sr6LifePathState> Load(WorkspaceStoredDocument saved, Sr6LifePathContent? content)
    {
        var state = saved.Document.AuxiliaryState;
        var bootstrap = state.CharacterCreationBootstrapBinding;
        if (saved.Document.RulesetId != RulesetDefaults.Sr6 || bootstrap is not { BuildMethod: Sr6CharacterCreationBuildMethods.LifePath }
            || !Equals(Sr6LifePathIntegrity.WithoutHistory(state),
                new WorkspaceDocumentAuxiliaryState(CharacterCreationBootstrapBinding: bootstrap)))
            return Blocked<Sr6LifePathState>(Sr6CreationFoundationBlockers.PendingDraftRequired);
        var initial = saved.Document with { State = saved.Document.State with
            { AuxiliaryState = Sr6LifePathIntegrity.WithoutHistory(state) } };
        if (!new Sr6CharacterCreationBootstrapProvider().IsCurrent(saved.Id, initial))
            return Blocked<Sr6LifePathState>(Sr6CreationFoundationBlockers.StaleBinding);
        if (!Sr6LifePathIntegrity.IsValidLedger(saved.Id, saved.ContentRevision, state))
            return Blocked<Sr6LifePathState>(Sr6LifePathBlockers.HistoryInvalid);
        if (content is not null && !content.TryFreeze(out content))
            return Blocked<Sr6LifePathState>(Sr6LifePathBlockers.ContentUnavailable);
        if (content is null && state.Sr6LifePathReceipts is not null)
            return Blocked<Sr6LifePathState>(Sr6LifePathBlockers.ContentUnavailable);
        foreach (var profile in state.Sr6LifePathProfileReceipts ?? [])
        {
            var prior = initial with { State = initial.State with { Payload = profile.PreviousCharacterXml,
                AuxiliaryState = new WorkspaceDocumentAuxiliaryState(CharacterCreationBootstrapBinding: profile.PreviousBootstrap) } };
            if (!new Sr6CharacterCreationBootstrapProvider().IsCurrent(saved.Id, prior)
                || profile.Command.Binding.AuthorityDigest != Authority(profile.PreviousBootstrap, content))
                return Blocked<Sr6LifePathState>(Sr6LifePathBlockers.HistoryInvalid);
        }
        foreach (var receipt in state.Sr6LifePathReceipts ?? [])
        {
            var acceptedBootstrap = state.Sr6LifePathProfileReceipts?
                .Select(p => p.PreviousBootstrap).FirstOrDefault(b => b.BindingDigest == receipt.Command.Binding.BootstrapBindingDigest) ?? bootstrap;
            var expected = Evaluate(acceptedBootstrap, receipt.Command.Binding, receipt.Command.Selection,
                receipt.Preview.ChapterIndex, content!);
            if (expected is null || expected.PreviewDigest != receipt.Preview.PreviewDigest)
                return Blocked<Sr6LifePathState>(Sr6LifePathBlockers.HistoryInvalid);
        }
        var binding = new Sr6CreationFoundationBinding(saved.Id, saved.ContentRevision, saved.SavedRevision,
            saved.Document.AuxiliaryStateDigest, bootstrap.BindingDigest, Authority(bootstrap, content));
        int next = state.Sr6LifePathReceipts?.Count ?? 0;
        return Success(new Sr6LifePathState(binding, content?.Identity,
            content is not null && next < content.Chapters.Count ? content.Chapters[next] : [],
            content is null ? [Sr6LifePathBlockers.ContentUnavailable] : [], content is null ? RequiredContent : null));
    }

    public static CharacterCreationFoundationResult<Sr6LifePathPreview> Preview(WorkspaceStoredDocument saved,
        Sr6CreationFoundationBinding binding, Sr6LifePathSelection selection) => Preview(saved, binding, selection, AdmittedContent);

    internal static CharacterCreationFoundationResult<Sr6LifePathPreview> Preview(WorkspaceStoredDocument saved,
        Sr6CreationFoundationBinding binding, Sr6LifePathSelection selection, Sr6LifePathContent? content)
    {
        var loaded = Load(saved, content);
        if (loaded.Value is not { } current) return new(loaded.Outcome, null, loaded.Blockers);
        if (!Sr6CreationFoundationIntegrity.ValidBinding(binding) || binding != current.Binding)
            return Blocked<Sr6LifePathPreview>(Sr6CreationFoundationBlockers.StaleBinding);
        if (content is null || !content.TryFreeze(out content))
            return Blocked<Sr6LifePathPreview>(Sr6LifePathBlockers.ContentUnavailable);
        var preview = Evaluate(saved.Document.AuxiliaryState.CharacterCreationBootstrapBinding!, binding, selection,
            saved.Document.AuxiliaryState.Sr6LifePathReceipts?.Count ?? 0, content);
        return preview is null ? Blocked<Sr6LifePathPreview>(Sr6LifePathBlockers.SelectionUnavailable) : Success(preview);
    }

    private static Sr6LifePathPreview? Evaluate(CharacterCreationBootstrapBinding bootstrap,
        Sr6CreationFoundationBinding binding, Sr6LifePathSelection selection, int index, Sr6LifePathContent content)
    {
        if (!Sr6LifePathIntegrity.Selection(selection) || binding.AuthorityDigest != Authority(bootstrap, content)
            || index < 0 || index >= content.Chapters.Count) return null;
        var option = content.Chapters[index].SingleOrDefault(o => o.Selection == selection);
        if (!Sr6LifePathIntegrity.TryFreezeOption(option, out var frozen)) return null;
        var preview = new Sr6LifePathPreview(binding, content.Identity, index, frozen, "");
        return preview with { PreviewDigest = Sr6LifePathIntegrity.PreviewDigest(preview) };
    }

    public static CharacterCreationFoundationResult<Sr6LifePathCommit>? Lookup(WorkspaceStoredDocument saved,
        Sr6LifePathConfirmRequest request) => Lookup(saved, request, AdmittedContent);

    internal static CharacterCreationFoundationResult<Sr6LifePathCommit>? Lookup(WorkspaceStoredDocument saved,
        Sr6LifePathConfirmRequest request, Sr6LifePathContent? content)
    {
        if (!Sr6LifePathIntegrity.IsConfirmed(request))
            return Blocked<Sr6LifePathCommit>(Sr6CreationFoundationBlockers.ConfirmationRequired);
        var loaded = Load(saved, content);
        if (loaded.Value is null) return new(loaded.Outcome, null, loaded.Blockers);
        if (loaded.Value.Blockers.Count > 0) return Blocked<Sr6LifePathCommit>(loaded.Value.Blockers[0]);
        if (saved.Document.AuxiliaryState.Sr6LifePathPlayerStoryReceipts?.Any(r => r.Command.OperationId == request.OperationId) == true
            || saved.Document.AuxiliaryState.Sr6LifePathProfileReceipts?.Any(r => r.Command.OperationId == request.OperationId) == true)
            return Blocked<Sr6LifePathCommit>(Sr6CreationFoundationBlockers.OperationConflict);
        var prior = saved.Document.AuxiliaryState.Sr6LifePathReceipts?.SingleOrDefault(r => r.Command.OperationId == request.OperationId);
        if (prior is null) return null;
        return saved.CanReplayReceipt(prior.CommittedContentRevision)
            && Sr6LifePathIntegrity.Digest(prior.Command) == Sr6LifePathIntegrity.Digest(request)
            ? Success(new Sr6LifePathCommit(prior, true))
            : Blocked<Sr6LifePathCommit>(Sr6CreationFoundationBlockers.OperationConflict);
    }

    public static bool TryBuild(WorkspaceStoredDocument saved, Sr6LifePathConfirmRequest request,
        out WorkspaceDocument document, out Sr6LifePathReceipt receipt)
        => TryBuild(saved, request, AdmittedContent, out document, out receipt);

    internal static bool TryBuild(WorkspaceStoredDocument saved, Sr6LifePathConfirmRequest request, Sr6LifePathContent? content,
        out WorkspaceDocument document, out Sr6LifePathReceipt receipt)
    {
        document = null!;
        receipt = null!;
        if (!Sr6LifePathIntegrity.IsConfirmed(request) || Lookup(saved, request, content) is not null
            || Sr6LifePathIntegrity.ReceiptCount(saved.Document.AuxiliaryState) >= Sr6LifePathIntegrity.MaximumReceipts) return false;
        var preview = Preview(saved, request.Binding, request.Selection, content).Value;
        if (preview is null || preview.PreviewDigest != request.PreviewDigest) return false;
        var unsigned = new Sr6LifePathReceipt(Sr6LifePathReceipt.SchemaV1, request, preview, saved.ContentRevision + 1, "");
        receipt = unsigned with { ReceiptDigest = Sr6LifePathIntegrity.ReceiptDigest(unsigned) };
        document = saved.Document with { State = saved.Document.State with { AuxiliaryState = saved.Document.AuxiliaryState with
            { Sr6LifePathReceipts = [.. saved.Document.AuxiliaryState.Sr6LifePathReceipts ?? [], receipt] } } };
        return Sr6LifePathIntegrity.IsValidLedger(saved.Id, receipt.CommittedContentRevision, document.AuxiliaryState);
    }

    public static CharacterCreationFoundationResult<Sr6LifePathStoryProjection> ProjectStory(WorkspaceStoredDocument saved,
        Sr6CreationFoundationBinding binding) => ProjectStory(saved, binding, AdmittedContent);

    internal static CharacterCreationFoundationResult<Sr6LifePathStoryProjection> ProjectStory(WorkspaceStoredDocument saved,
        Sr6CreationFoundationBinding binding, Sr6LifePathContent? content)
    {
        var loaded = Load(saved, content);
        if (loaded.Value is not { } current) return new(loaded.Outcome, null, loaded.Blockers);
        if (binding != current.Binding) return Blocked<Sr6LifePathStoryProjection>(Sr6CreationFoundationBlockers.StaleBinding);
        var chapters = (saved.Document.AuxiliaryState.Sr6LifePathReceipts ?? []).Select(r =>
            new Sr6LifePathStoryChapter(r.Preview.ChapterIndex, r.Command.Selection, r.Preview.Option.Label,
                r.Preview.Content, r.Preview.Option.SourceAnchorIds.ToArray(), r.Preview.Option.Facts.ToArray(),
                r.ReceiptDigest, r.CommittedContentRevision)).ToArray();
        var playerChapters = (saved.Document.AuxiliaryState.Sr6LifePathPlayerStoryReceipts ?? [])
            .GroupBy(r => r.Command.Chapter.ChapterId, StringComparer.Ordinal).Select(group => group.Last())
            .Select(r => new Sr6LifePathAcceptedPlayerChapter(r.Command.Chapter, r.ReceiptDigest, r.CommittedContentRevision)).ToArray();
        return Success(new Sr6LifePathStoryProjection(saved.Id, current.Binding, chapters, current.Blockers, current.RequiredContent)
        {
            PlayerChapters = playerChapters
        });
    }

    private static string Authority(CharacterCreationBootstrapBinding bootstrap, Sr6LifePathContent? content)
        => Sr6LifePathIntegrity.Digest(new { Schema = "chummer.sr6.life-path-authority.v1", bootstrap.BindingDigest, Content = content });
    private static CharacterCreationFoundationResult<T> Blocked<T>(string blocker) where T : class
        => Sr6CreationFoundationRules.Blocked<T>(blocker);
    private static CharacterCreationFoundationResult<T> Success<T>(T value) where T : class
        => new(CharacterCreationFoundationOutcomes.Success, value, []);
}

// Internal test seam until reviewed SR6 content is admitted. No public catalog injection or invented mechanics.
internal sealed record Sr6LifePathContent(Sr6LifePathContentIdentity Identity,
    IReadOnlyList<IReadOnlyList<Sr6LifePathOption>> Chapters)
{
    internal bool TryFreeze(out Sr6LifePathContent frozen)
    {
        frozen = null!;
        if (!Sr6LifePathIntegrity.Content(Identity) || Chapters is not { Count: > 0 and <= Sr6LifePathIntegrity.MaximumReceipts }) return false;
        var chapters = new List<IReadOnlyList<Sr6LifePathOption>>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chapter in Chapters.ToArray())
        {
            if (chapter is not { Count: > 0 and <= 128 }) return false;
            var options = new List<Sr6LifePathOption>();
            foreach (var option in chapter.ToArray())
            {
                if (!Sr6LifePathIntegrity.TryFreezeOption(option, out var copy)) return false;
                options.Add(copy);
            }
            string id = options[0].Selection.ChapterId;
            if (!ids.Add(id) || options.Any(o => o.Selection.ChapterId != id)
                || options.Select(o => o.Selection).Distinct().Count() != options.Count) return false;
            chapters.Add(options.ToArray());
        }
        frozen = this with { Chapters = chapters.ToArray() };
        return true;
    }
}
