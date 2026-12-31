using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Rulesets.Sr6;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    private const int MaximumSr6PlayReceipts = 4096;

    // Inspect the wire envelope before a serializer can discard duplicate or
    // unknown protected fields. Ordinary records retain their additive decoder.
    private static PersistedWorkspaceRecord? ReadAdmittedWorkspaceRecord(Stream stream)
    {
        using var json = JsonDocument.Parse(stream);
        return ReadAdmittedWorkspaceRecord(json.RootElement);
    }

    private static PersistedWorkspaceRecord? ReadAdmittedWorkspaceRecord(ReadOnlyMemory<byte> bytes)
    {
        using var json = JsonDocument.Parse(bytes);
        return ReadAdmittedWorkspaceRecord(json.RootElement);
    }

    private static PersistedWorkspaceRecord? ReadAdmittedWorkspaceRecord(JsonElement element, bool strict = false)
    {
        if (element.ValueKind == JsonValueKind.Null) return null;
        bool protectedHistory = RequireAdmittedWorkspaceRecordWire(element);
        if (strict || protectedHistory) RequireUniqueContinuationProperties(element);
        var record = strict || protectedHistory
            ? element.Deserialize<PersistedWorkspaceRecord>(ContinuationReadOptions)
            : element.Deserialize(WorkspaceRecordJsonContext.Default.PersistedWorkspaceRecord);
        if (record is not null && !HasSupportedSr6RecordSchema(record))
            throw new JsonException("Invalid protected workspace envelope.");
        if (record?.AuxiliaryState?.Sr6PlayReceipts is not null
            && (!TryMaterializeRecord(record, out _, out long revision, out _, out _)
                || record.LocalHistory is not { } history || !history.IsValid(revision)))
            throw new JsonException("Invalid protected SR6 play state.");
        return record;
    }

    private static bool RequireAdmittedWorkspaceRecordWire(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new JsonException("Invalid workspace record.");
        var envelopeNames = new HashSet<string>(StringComparer.Ordinal);
        int? version = null;
        bool career = false, play = false;
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name is nameof(PersistedWorkspaceRecord.RecordSchemaVersion)
                or nameof(PersistedWorkspaceRecord.AuxiliaryState))
            {
                if (!envelopeNames.Add(property.Name)) throw new JsonException("Duplicate protected workspace field.");
            }
            if (property.Name == nameof(PersistedWorkspaceRecord.RecordSchemaVersion)
                && property.Value.ValueKind != JsonValueKind.Null)
            {
                if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out int schema)
                    || schema < 1 || schema > Sr6PlayRecordSchemaVersion)
                    throw new JsonException("Unsupported workspace record schema.");
                version = schema;
            }
            if (property.Name != nameof(PersistedWorkspaceRecord.AuxiliaryState)
                || property.Value.ValueKind != JsonValueKind.Object) continue;
            var protectedNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in property.Value.EnumerateObject())
            {
                if (field.Name.StartsWith("Sr6", StringComparison.Ordinal) && !protectedNames.Add(field.Name))
                    throw new JsonException("Duplicate protected SR6 field.");
                if (field.Name is not (nameof(WorkspaceDocumentAuxiliaryState.Sr6CareerAttributeReceipts)
                    or nameof(WorkspaceDocumentAuxiliaryState.Sr6PlayReceipts)) || field.Value.ValueKind == JsonValueKind.Null)
                    continue;
                if (field.Value.ValueKind != JsonValueKind.Array || field.Value.GetArrayLength() is 0 or > MaximumSr6PlayReceipts)
                    throw new JsonException("Invalid protected SR6 receipt history.");
                if (field.Name == nameof(WorkspaceDocumentAuxiliaryState.Sr6PlayReceipts)) play = true;
                else career = true;
            }
        }
        if ((version == Sr6PlayRecordSchemaVersion) != play
            || (version == Sr6CareerAttributeRecordSchemaVersion) != (career && !play))
            throw new JsonException("Workspace schema does not match protected SR6 history.");

        return career || play;
    }

    private static bool HasSupportedSr6RecordSchema(PersistedWorkspaceRecord record)
    {
        bool play = record.AuxiliaryState?.Sr6PlayReceipts is { Count: > 0 };
        bool career = record.AuxiliaryState?.Sr6CareerAttributeReceipts is { Count: > 0 };
        // The first protected receipt must be readable by the cold store. Check
        // the same envelope on publication, materialization and deserialization.
        if ((career || play) && (record.Envelope is null || record.Content is not null || record.Xml is not null
            || string.IsNullOrWhiteSpace(record.Format) || !TryParseFormat(record.Format, out var format)
            || format != WorkspaceDocumentFormat.NativeXml || record.Envelope.RulesetId != RulesetDefaults.Sr6
            || record.RulesetId is not null || record.Envelope.SchemaVersion != CurrentWorkspaceSchemaVersion
            || record.Envelope.PayloadKind is not (WorkspacePayloadKind or "sr6/chum6-xml")))
            return false;
        return (record.RecordSchemaVersion is null or >= 1 and <= Sr6PlayRecordSchemaVersion)
            && (record.RecordSchemaVersion == Sr6PlayRecordSchemaVersion) == play
            && (record.RecordSchemaVersion == Sr6CareerAttributeRecordSchemaVersion) == (career && !play)
            && record.AuxiliaryState?.Sr6PlayReceipts is not { Count: 0 or > MaximumSr6PlayReceipts }
            && record.AuxiliaryState?.Sr6CareerAttributeReceipts is not { Count: 0 or > MaximumSr6PlayReceipts };
    }

    private static bool IsValidSr6PlayDocument(CharacterWorkspaceId id, long revision, WorkspaceDocument document)
        => Sr6PlayIntegrity.IsValidLedger(id, revision, document.AuxiliaryState)
            && Sr6PlayIntegrity.MatchesCurrentState(document.Content, document.AuxiliaryState)
            && (document.AuxiliaryState is { Sr6PlayReceipts: null, Sr6CareerAttributeReceipts: null }
                || Sr6PlayIntegrity.HasNativeEnvelope(document));

    private static bool IsValidSr6PlayIdentity(OwnerScope owner, CharacterWorkspaceId id,
        WorkspaceLocalHistory history, WorkspaceDocumentAuxiliaryState state)
        => state.Sr6PlayReceipts is null || state.Sr6PlayReceipts.All(entry =>
            entry?.Command?.Review is { } review && review.WorkspaceId == id && review.OwnerId == owner.NormalizedValue
                && (review.IncarnationId == history.IncarnationId || history.IsImportedRevision(entry.CommittedRevision)));

    private static void RequirePreservedSr6PlayHistory(PersistedWorkspaceRecord? previous, PersistedWorkspaceRecord replacement)
    {
        if (!HasSupportedSr6RecordSchema(replacement)
            || previous is not null && !HasSupportedSr6RecordSchema(previous))
            throw new IOException("Workspace schema does not match protected SR6 history.");
        if (previous?.AuxiliaryState?.Sr6PlayReceipts is not { } receipts) return;
        if (replacement.AuxiliaryState?.Sr6PlayReceipts is not { } next || next.Count < receipts.Count
            || Sr6PlayIntegrity.Digest(receipts) != Sr6PlayIntegrity.Digest(next.Take(receipts.Count).ToArray()))
            throw new IOException("SR6 play history cannot be removed or rewritten.");
    }

    // Generic saves, metadata edits, checkpoints and Career writes preserve the
    // ledger exactly. An ordinary restore imports only its exact admitted snapshot.
    private void ValidateSr6PlayWrite(string path, PersistedWorkspaceRecord? previous,
        PersistedWorkspaceRecord replacement, Sr6PlayCommand? admitted,
        Sr6ContinuationWriteAdmission? continuation = null)
    {
        RequirePreservedSr6PlayHistory(previous, replacement);
        var next = replacement.AuxiliaryState?.Sr6PlayReceipts;
        var prior = previous?.AuxiliaryState?.Sr6PlayReceipts;
        if (admitted is not null && continuation is not null)
            throw new IOException("SR6 import cannot execute a play command.");
        if (admitted is null && continuation is null && Sr6PlayIntegrity.Digest(prior) != Sr6PlayIntegrity.Digest(next))
            throw new IOException("Only an SR6 play transaction may append play history.");
        if (next is null)
        {
            if (admitted is not null) throw new IOException("SR6 play receipt is missing.");
            return;
        }
        if (next.Count == 0 || next[0]?.Command?.Review is not { } binding
            || replacement.ContentRevision is not long revision
            || !Sr6PlayIntegrity.IsValidLedger(binding.WorkspaceId, revision, replacement.AuxiliaryState!))
            throw new IOException("SR6 play history is invalid.");
        var owner = binding.OwnerId == OwnerScope.LocalSingleUser.NormalizedValue
            ? OwnerScope.LocalSingleUser : new OwnerScope(binding.OwnerId);
        if ((!owner.IsLocalSingleUser && IsInvalidScopedOwner(owner))
            || TryGetPath(owner, binding.WorkspaceId) is not { } expected || !PathComparer.Equals(path, expected)
            || replacement.LocalHistory is not { } history
            || !history.IsValid(revision)
            || !IsValidSr6PlayIdentity(owner, binding.WorkspaceId, history, replacement.AuxiliaryState!)
            || !TryMaterializeRecord(replacement, out var document, out _, out _, out _)
            || !IsValidSr6PlayDocument(binding.WorkspaceId, revision, document))
            throw new IOException("SR6 play history does not match its workspace.");
        if (admitted is null) return;
        var review = admitted.Review;
        var receipt = next[^1];
        if (!Sr6PlayIntegrity.IsConfirmed(admitted) || previous is null
            || next.Count != (prior?.Count ?? 0) + 1
            || review.WorkspaceId != binding.WorkspaceId || review.OwnerId != owner.NormalizedValue
            || previous.LocalHistory is null || review.IncarnationId != previous.LocalHistory.IncarnationId
            || replacement.LocalHistory != previous.LocalHistory
            || previous.ContentRevision != review.WorkspaceRevision || previous.SavedRevision != review.SavedRevision
            || previous.ContentRevision != previous.SavedRevision || revision != review.WorkspaceRevision + 1
            || replacement.SavedRevision != revision || receipt.CommittedRevision != revision
            || Sr6PlayIntegrity.Digest(receipt.Command) != Sr6PlayIntegrity.Digest(admitted)
            || Sr6PlayIntegrity.ReceiptDigest(receipt) != receipt.ReceiptDigest)
            throw new IOException("SR6 play publication does not match the admitted command.");
    }

    public string Sr6PlayRuntimeDigest => Sr6PlayIntegrity.Digest(new
    {
        Schema = Sr6PlaySchemas.ReviewV1,
        Rules = typeof(Sr6PlayRules).Module.ModuleVersionId,
        Application = typeof(Sr6PlayIntegrity).Module.ModuleVersionId,
        Contracts = typeof(Sr6PlayReview).Module.ModuleVersionId,
        Store = typeof(FileWorkspaceStore).Module.ModuleVersionId
    });

    public Sr6PlayResult CommitSr6Play(OwnerScope owner, Sr6PlayCommand command)
    {
        if ((!owner.IsLocalSingleUser && IsInvalidScopedOwner(owner))
            || !Sr6PlayIntegrity.TryFreezeCommand(command, out command) || command.Review.OwnerId != owner.NormalizedValue)
            return new(Sr6PlayOutcome.Conflict, Error: "sr6_play_command_invalid");
        var id = command.Review.WorkspaceId;
        string? path = TryGetPath(owner, id);
        if (path is null) return new(Sr6PlayOutcome.Missing);
        bool committed = false;
        try
        {
            if (!TrySecureExistingWorkspaceDirectory(owner, allowLegacyMigration: false))
                return new(Sr6PlayOutcome.Unavailable, Error: "sr6_play_workspace_unavailable");
            using WorkspaceOperationLease operation = AcquireWorkspaceOperation(owner, path);
            var read = ReadWorkspaceUnderLease(owner, id, path, out var delegatedLedger);
            if (!read.Success || read.Value is not { } saved)
                return new(Sr6PlayOutcome.Unavailable, Error: "sr6_play_workspace_unavailable");
            // Historical lookup precedes current-rule, pending-operation and CAS
            // gates. An imported operation remains reserved, never replayable.
            var historical = Sr6PlayIntegrity.Lookup(saved, command);
            if (historical.Outcome != Sr6PlayOutcome.NotFound) return historical;
            if (HasPendingGearEquipment(saved))
                return new(Sr6PlayOutcome.Unavailable, Error: "sr6_play_pending_equipment");
            if (saved.LocalHistory?.IncarnationId != command.Review.IncarnationId
                || saved.ContentRevision != command.Review.WorkspaceRevision
                || saved.SavedRevision != command.Review.SavedRevision || saved.ContentRevision != saved.SavedRevision)
                return new(Sr6PlayOutcome.Conflict, Error: "sr6_play_workspace_changed");
            var result = Sr6PlayRules.Prepare(saved, owner, command, Sr6PlayRuntimeDigest, out var replacement);
            if (result.Outcome != Sr6PlayOutcome.Applied || replacement is null) return result;
            if (result.Receipt is not { } receipt
                || !IsValidAuxiliaryState(id, receipt.CommittedRevision, replacement.AuxiliaryState)
                || !IsValidSr6PlayDocument(id, receipt.CommittedRevision, replacement))
                return new(Sr6PlayOutcome.Corrupt, Error: "sr6_play_auxiliary_invalid");
            var record = BuildPersistedRecord(replacement, receipt.CommittedRevision, receipt.CommittedRevision,
                saved.LocalHistory!, delegatedLedger, saved.DelegatedGmHistorySegmentStarts);
            WriteRecordAtomically(path, record, WorkspaceWriteDisposition.ReplaceExisting,
                admittedSr6PlayCommand: command, beforeTargetReplace: () =>
                {
                    var rechecked = Sr6PlayRules.Prepare(saved, owner, command, Sr6PlayRuntimeDigest, out var current);
                    if (rechecked.Outcome != Sr6PlayOutcome.Applied || current is null
                        || current.Content != replacement.Content || current.AuxiliaryStateDigest != replacement.AuxiliaryStateDigest)
                        throw new IOException("sr6_play_authority_changed_before_replace");
                });
            committed = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Replacement may already be durable. Reconcile this operation once;
            // never retry a write or issue a second operation after a lost reply.
        }
        var observed = owner.IsLocalSingleUser ? Get(id) : Get(owner, id);
        if (observed.Success && observed.Value is { } currentSaved)
        {
            var recovered = Sr6PlayIntegrity.Lookup(currentSaved, command);
            if (recovered.Outcome != Sr6PlayOutcome.NotFound)
                return committed && recovered.Outcome == Sr6PlayOutcome.Replayed
                    ? recovered with { Outcome = Sr6PlayOutcome.Applied } : recovered;
        }
        return new(Sr6PlayOutcome.Unavailable, Error: "sr6_play_commit_unknown_retry_same_operation");
    }
}
