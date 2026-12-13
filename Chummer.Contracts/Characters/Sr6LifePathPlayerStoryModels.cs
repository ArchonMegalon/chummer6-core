namespace Chummer.Contracts.Characters;

/// <summary>Player-authored prose. Never a source-admitted module, rule fact, cost, or grant.</summary>
public sealed record Sr6LifePathPlayerChapter(string ChapterId, string Title, string Text);

public sealed record Sr6LifePathPlayerStoryPreview(Sr6CreationFoundationBinding Binding,
    Sr6LifePathPlayerChapter Chapter, string PreviewDigest);

public sealed record Sr6LifePathPlayerStoryConfirmRequest(Sr6CreationFoundationBinding Binding,
    Sr6LifePathPlayerChapter Chapter, string PreviewDigest, Guid OperationId, bool ExplicitlyConfirmed);

public sealed record Sr6LifePathPlayerStoryReceipt(string Schema, Sr6LifePathPlayerStoryConfirmRequest Command,
    Sr6LifePathPlayerStoryPreview Preview, long CommittedContentRevision, string ReceiptDigest)
{
    public const string SchemaV1 = "chummer.sr6.life-path-player-story-receipt.v1";
}

public sealed record Sr6LifePathPlayerStoryCommit(Sr6LifePathPlayerStoryReceipt Receipt, bool Replayed);

/// <summary>Latest accepted prose for a stable player chapter identity; edits retain earlier receipts.</summary>
public sealed record Sr6LifePathAcceptedPlayerChapter(Sr6LifePathPlayerChapter Chapter,
    string ReceiptDigest, long AcceptedRevision);
