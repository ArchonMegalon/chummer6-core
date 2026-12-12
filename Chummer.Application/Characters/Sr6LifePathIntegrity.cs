using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>Transport and ledger integrity only; the SR6 module must independently admit content.</summary>
public static class Sr6LifePathIntegrity
{
    public const int MaximumReceipts = 128;
    public static string Digest<T>(T value) => Sr6CreationFoundationIntegrity.Digest(value);
    public static string PreviewDigest(Sr6LifePathPreview value) => Digest(value with { PreviewDigest = "" });
    public static string ReceiptDigest(Sr6LifePathReceipt value) => Digest(value with { ReceiptDigest = "" });
    public static bool Text(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 512;
    public static bool Selection(Sr6LifePathSelection? value) => value is not null
        && Text(value.ChapterId) && Text(value.OptionId) && Text(value.OptionVersion);
    public static bool Content(Sr6LifePathContentIdentity? value) => value is { RulesetId: RulesetDefaults.Sr6 }
        && Text(value.CatalogId) && Text(value.CatalogVersion) && Text(value.SourceId) && Text(value.SourceVersion)
        && value.SourceSha256 is { Length: 64 } && value.SourceSha256.All(c => char.IsAsciiHexDigitLower(c))
        && CharacterCreationBootstrapBindingDigest.IsCanonical(value.FrozenAmendsDigest);

    public static bool TryFreezeOption(Sr6LifePathOption? value, out Sr6LifePathOption frozen)
    {
        frozen = null!;
        if (value is null || !Selection(value.Selection) || !Text(value.Label)
            || value.SourceAnchorIds is not { Count: > 0 and <= 16 } || value.Facts is not { Count: > 0 and <= 64 }) return false;
        var anchors = value.SourceAnchorIds.ToArray();
        var facts = value.Facts.ToArray();
        if (anchors.Length is < 1 or > 16 || anchors.Any(a => !Text(a))
            || anchors.Distinct(StringComparer.Ordinal).Count() != anchors.Length
            || facts.Length is < 1 or > 64 || facts.Any(f => f is null || !Text(f.FactId) || !Text(f.Value))
            || facts.Select(f => f.FactId).Distinct(StringComparer.Ordinal).Count() != facts.Length) return false;
        frozen = value with { SourceAnchorIds = anchors, Facts = facts };
        return true;
    }

    public static bool IsConfirmed(Sr6LifePathConfirmRequest? request) => request is { ExplicitlyConfirmed: true }
        && request.OperationId != Guid.Empty && Sr6CreationFoundationIntegrity.ValidBinding(request.Binding)
        && request.Binding.ContentRevision < long.MaxValue && Selection(request.Selection)
        && CharacterCreationBootstrapBindingDigest.IsCanonical(request.PreviewDigest);

    public static WorkspaceDocumentAuxiliaryState WithoutHistory(WorkspaceDocumentAuxiliaryState state)
        => state with { Sr6LifePathReceipts = null, Sr6LifePathPlayerStoryReceipts = null };

    public static int ReceiptCount(WorkspaceDocumentAuxiliaryState state)
        => (state.Sr6LifePathReceipts?.Count ?? 0) + (state.Sr6LifePathPlayerStoryReceipts?.Count ?? 0);

    public static bool PlayerChapter(Sr6LifePathPlayerChapter? chapter)
        => chapter is not null && Text(chapter.ChapterId) && Text(chapter.Title)
           && !string.IsNullOrWhiteSpace(chapter.Text) && chapter.Text.Length <= 16384;

    public static string PlayerStoryPreviewDigest(Sr6LifePathPlayerStoryPreview value) => Digest(value with { PreviewDigest = "" });
    public static string PlayerStoryReceiptDigest(Sr6LifePathPlayerStoryReceipt value) => Digest(value with { ReceiptDigest = "" });

    public static bool IsPlayerStoryConfirmed(Sr6LifePathPlayerStoryConfirmRequest? request)
        => request is { ExplicitlyConfirmed: true } && request.OperationId != Guid.Empty
           && Sr6CreationFoundationIntegrity.ValidBinding(request.Binding) && request.Binding.ContentRevision < long.MaxValue
           && PlayerChapter(request.Chapter) && CharacterCreationBootstrapBindingDigest.IsCanonical(request.PreviewDigest);

    private static bool ValidPlayerStoryReceipt(Sr6LifePathPlayerStoryReceipt receipt)
        => receipt.Schema == Sr6LifePathPlayerStoryReceipt.SchemaV1 && IsPlayerStoryConfirmed(receipt.Command)
           && receipt.Preview is { } preview && preview.Binding == receipt.Command.Binding
           && preview.Chapter == receipt.Command.Chapter && preview.PreviewDigest == receipt.Command.PreviewDigest
           && preview.PreviewDigest == PlayerStoryPreviewDigest(preview) && receipt.ReceiptDigest == PlayerStoryReceiptDigest(receipt);

    public static bool IsValidLedger(CharacterWorkspaceId id, long revision, WorkspaceDocumentAuxiliaryState state)
    {
        var receipts = state.Sr6LifePathReceipts;
        var stories = state.Sr6LifePathPlayerStoryReceipts;
        if (receipts is null && stories is null) return true;
        var bootstrap = state.CharacterCreationBootstrapBinding;
        if (receipts is { Count: < 1 or > MaximumReceipts } || stories is { Count: < 1 or > MaximumReceipts }
            || ReceiptCount(state) > MaximumReceipts || receipts?.Any(r => r is null) == true || stories?.Any(r => r is null) == true
            || bootstrap is not { RulesetId: RulesetDefaults.Sr6, BuildMethod: Sr6CharacterCreationBuildMethods.LifePath }
            || bootstrap.WorkspaceId != id || !CharacterCreationBootstrapBindingDigest.IsValid(bootstrap)
            || !Equals(WithoutHistory(state), new WorkspaceDocumentAuxiliaryState(CharacterCreationBootstrapBinding: bootstrap))) return false;
        var operations = new HashSet<Guid>();
        long previous = bootstrap.InitialContentRevision;
        int moduleIndex = 0, storyIndex = 0;
        var prior = WithoutHistory(state);
        // Both independently typed ledgers share the workspace revision and operation namespace.
        while (moduleIndex < (receipts?.Count ?? 0) || storyIndex < (stories?.Count ?? 0))
        {
            var module = moduleIndex < (receipts?.Count ?? 0) ? receipts![moduleIndex] : null;
            var story = storyIndex < (stories?.Count ?? 0) ? stories![storyIndex] : null;
            Sr6CreationFoundationBinding binding;
            Guid operation;
            long committed;
            if (module is not null && (story is null || module.CommittedContentRevision <= story.CommittedContentRevision))
            {
                var command = module.Command;
                var preview = module.Preview;
                if (module.Schema != Sr6LifePathReceipt.SchemaV1 || !IsConfirmed(command)
                    || preview is null || preview.Binding != command.Binding || preview.ChapterIndex != moduleIndex
                    || !Content(preview.Content) || !TryFreezeOption(preview.Option, out _)
                    || preview.Option.Selection != command.Selection || preview.PreviewDigest != command.PreviewDigest
                    || preview.PreviewDigest != PreviewDigest(preview) || module.ReceiptDigest != ReceiptDigest(module)) return false;
                binding = command.Binding;
                operation = command.OperationId;
                committed = module.CommittedContentRevision;
                moduleIndex++;
            }
            else
            {
                if (story is null || !ValidPlayerStoryReceipt(story)) return false;
                binding = story.Command.Binding;
                operation = story.Command.OperationId;
                committed = story.CommittedContentRevision;
                storyIndex++;
            }
            if (!operations.Add(operation) || binding.WorkspaceId != id
                || binding.BootstrapBindingDigest != bootstrap.BindingDigest || binding.ContentRevision != previous
                || previous == long.MaxValue || committed != previous + 1 || committed > revision
                || binding.AuxiliaryStateDigest != WorkspaceDocumentAuxiliaryStateDigest.Compute(prior)) return false;
            prior = state with
            {
                Sr6LifePathReceipts = moduleIndex == 0 ? null : receipts!.Take(moduleIndex).ToArray(),
                Sr6LifePathPlayerStoryReceipts = storyIndex == 0 ? null : stories!.Take(storyIndex).ToArray()
            };
            previous = committed;
        }
        return previous == revision;
    }
}
