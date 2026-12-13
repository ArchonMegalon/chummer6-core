namespace Chummer.Contracts.Characters;

/// <summary>Personal prose only. No method, settings, source, or mechanical changes.</summary>
public sealed record Sr6LifePathProfile(string Concept, string Description, string Background);

public sealed record Sr6LifePathProfileConfirmRequest(Sr6CreationFoundationBinding Binding,
    Sr6LifePathProfile Profile, Guid OperationId, bool ExplicitlyConfirmed);

/// <summary>Retains the exact prior XML and authority so a profile transition can be
/// revalidated without rewriting any accepted chapter or its original binding.</summary>
public sealed record Sr6LifePathProfileReceipt(string Schema, Sr6LifePathProfileConfirmRequest Command,
    string PreviousCharacterXml, CharacterCreationBootstrapBinding PreviousBootstrap,
    CharacterCreationBootstrapBinding Bootstrap, long CommittedContentRevision, string ReceiptDigest)
{
    public const string SchemaV1 = "chummer.sr6.life-path-profile-receipt.v1";
}

public sealed record Sr6LifePathProfileCommit(Sr6LifePathProfileReceipt Receipt, bool Replayed);
