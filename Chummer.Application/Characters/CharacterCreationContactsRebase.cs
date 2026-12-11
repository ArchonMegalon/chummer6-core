using System.Text.Json;
using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Application.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>In-process review handle, minted only after full source/campaign review.
/// No public constructor or writable collections. Persist ordinary Draft receipt lookup
/// data for reconciliation; this object is not a portable authority envelope.</summary>
public sealed class CharacterCreationContactsRebasePreview
{
    private readonly CharacterCreationCompletionDraftReview review;
    private readonly byte[] contact;
    public CharacterCreationContactPreview Contact => JsonSerializer.Deserialize<CharacterCreationContactPreview>(contact)!;
    internal OwnerContextStamp Owner { get; }
    internal WorkspaceStoredDocument Original { get; }
    internal CharacterCreationCompletionReviewInputs Inputs { get; }

    internal CharacterCreationContactsRebasePreview(OwnerContextStamp owner,
        CharacterCreationCompletionDraftReview review, CharacterCreationContactPreview contact,
        WorkspaceStoredDocument original, CharacterCreationCompletionReviewInputs inputs)
    {
        Original = original; Inputs = inputs;
        this.contact = JsonSerializer.SerializeToUtf8Bytes(contact);
        Owner = owner;
        this.review = Copy(review);
    }

    public CharacterCreationCompletionDraftReview Review => Copy(review);
    public string PreviewDigest => review.DraftReviewDigest;
    public IReadOnlyList<CharacterCreationKarmaContactSelection> Contacts
        => Copy(review).Review.Request.Selections.Contacts;

    internal CharacterCreationCompletionDraftApplyRequest Command(string key, bool confirmed)
        => new(CharacterCreationCompletionDraftApplyRequest.SchemaV1, Copy(review), key, confirmed);

    public CharacterCreationCompletionDraftReceiptLookup ReceiptLookup(string idempotencyKey)
        => CharacterCreationCompletionDraftTransaction.LookupRequest(Command(idempotencyKey, true));

    private static CharacterCreationCompletionDraftReview Copy(CharacterCreationCompletionDraftReview value)
        => JsonSerializer.Deserialize<CharacterCreationCompletionDraftReview>(JsonSerializer.Serialize(value))!;

    public override string ToString() => nameof(CharacterCreationContactsRebasePreview);
}

/// <summary>Single-use private selection/calculation data, never a campaign grant.
/// Source work finishes before the host admits each new signed review phase.</summary>
public sealed class CharacterCreationContactsRebasePreparation
{
    internal sealed record Data(object Service, OwnerContextStamp Owner, WorkspaceStoredDocument Original,
        CharacterCreationCompletionReviewInputs Inputs, CharacterCreationCompletionReviewRequest Proposal,
        CharacterCreationContactPreview Contact, CharacterCreationCompletionDraftComputation? Computation);
    private Data? data;
    internal CharacterCreationContactsRebasePreparation(Data data) { this.data = data; }
    internal Data? Take(object expectedService, OwnerContextStamp expectedOwner)
    {
        var value = Interlocked.Exchange(ref data, null);
        return value?.Owner == expectedOwner && ReferenceEquals(value.Service, expectedService) ? value : null;
    }
    public override string ToString() => nameof(CharacterCreationContactsRebasePreparation);
}
