using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;

namespace Chummer.Rulesets.Sr6;

/// <summary>Reconstructs finalized SR6 continuation data using current Core rules.</summary>
public sealed class Sr6WorkspaceContinuationValidator : ISr6WorkspaceContinuationValidator
{
    private const int MaximumXmlCharacters = 16 * 1024 * 1024;

    public Sr6WorkspaceContinuationValidator() { }

    public bool TryValidate(WorkspaceStoredDocument candidate, OwnerScope owner, out string? authorityDigest)
    {
        authorityDigest = null;
        try
        {
            string ownerId = owner.NormalizedValue;
            if (ownerId.Length is 0 or > 256 || ownerId.Any(char.IsControl)
                || owner.UsesLocalSingleUserValue && !owner.IsLocalSingleUser
                || candidate?.Document?.State is null || candidate.LocalHistory is not null
                || candidate.HasDelegatedGmHistory || candidate.DelegatedGmHistorySegmentStarts is not { Count: 0 }
                || candidate.Document.RulesetId != RulesetDefaults.Sr6
                || candidate.Document.Format != WorkspaceDocumentFormat.NativeXml
                || candidate.Document.SchemaVersion != 1
                || candidate.Document.PayloadKind is not ("workspace" or "sr6/chum6-xml")
                || candidate.ContentRevision is <= 0 or >= long.MaxValue
                || candidate.SavedRevision != candidate.ContentRevision)
                return false;

            var state = candidate.Document.AuxiliaryState;
            if (state.Sr6CreationFinalizationArchive is not { OriginalState: { } original, Review: { } review } archive
                || !(state with { Sr6CreationFinalizationArchive = null,
                    Sr6CareerAttributeReceipts = null, Sr6PlayReceipts = null }).IsEmpty
                || original.CharacterCreationBootstrapBinding is not { } bootstrap
                || original.Sr6CreationFoundationDecisions is not { Count: > 0 and <= Sr6CreationFoundationIntegrity.MaximumDecisions }
                // Reject nested archives and foreign domains before copying or hashing.
                || !Equals(original, new WorkspaceDocumentAuxiliaryState(CharacterCreationBootstrapBinding: bootstrap,
                    Sr6CreationFoundationDecisions: original.Sr6CreationFoundationDecisions))
                || state.Sr6CareerAttributeReceipts is { Count: < 1 or > 4096 }
                || state.Sr6PlayReceipts is { Count: < 1 or > 4096 }
                || review.SourceAnchorIds is not { Count: > 0 and <= 128 }
                || review.Losses is not { Count: <= 128 }
                || !IsCharacterXml(candidate.Document.Content)
                || !IsCharacterXml(archive.OriginalDocument?.Content)
                || !IsCharacterXml(review.Document?.Content))
                return false;

            // Detach mutable lists, never invent a LocalHistory or private receipt proof.
            var captured = candidate.CopyDataOnly();
            string runtimeDigest = Sr6PlayIntegrity.Digest(new
            {
                Schema = "chummer.sr6.workspace-continuation-authority.v1",
                Rules = typeof(Sr6WorkspaceContinuationValidator).Module.ModuleVersionId,
                Application = typeof(ISr6WorkspaceContinuationValidator).Module.ModuleVersionId,
                Contracts = typeof(Sr6PlayReview).Module.ModuleVersionId
            });
            if (!Sr6CreationFinalizationIntegrity.IsValidCurrentDocument(captured.Document, captured.ContentRevision)
                || !Sr6SavedRunnerAuthority.TryResolveImportedCandidate(captured, owner, runtimeDigest, out var authority))
                return false;

            // Historical command bindings are data, not current runtime authority.
            // Reconstruction freshly checks the archive, source anchors, natural and
            // passive values, expenses and ordered play transitions against this runtime.
            authorityDigest = Sr6PlayIntegrity.Digest(new
            {
                OwnerId = ownerId, captured.Id, captured.LastUpdatedUtc,
                SourceDigest = Sr6SavedRunnerAuthority.SourceDigest(captured),
                authority!.RuleDigest, authority.Sources, authority.Natural, authority.Passive, authority.Play,
                PlaySources = Sr6PlayRules.Sources(authority.Sources, authority.Passive)
            });
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
            or IOException or XmlException or JsonException or FormatException or OverflowException
            or NullReferenceException or IndexOutOfRangeException or KeyNotFoundException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsCharacterXml(string? xml)
    {
        if (string.IsNullOrEmpty(xml) || xml.Length > MaximumXmlCharacters) return false;
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumXmlCharacters
        });
        var root = XDocument.Load(reader).Root;
        return root is not null && root.Name == "character" && !root.HasAttributes;
    }
}
