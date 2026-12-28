using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Sr5;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore : IWorkspaceCurrentMetadataStoreCapability
{
    public CommandResult<WorkspaceMetadataResult> UpdateMetadataCurrent(
        IOwnerContextAccessor owners, OwnerContextStamp expectedOwner, IOwnerContextLease ownerLease,
        CharacterWorkspaceId id, long expectedContentRevision, UpdateWorkspaceMetadata command,
        IRulesetWorkspaceCodecResolver unboundCodecs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        CommandResult<WorkspaceMetadataResult> Refused(WorkspaceOperationOutcome outcome = WorkspaceOperationOutcome.Unavailable)
            => new(false, null, "Metadata editing is unavailable for the current owner, revision and rule environment.",
                outcome == WorkspaceOperationOutcome.Success ? WorkspaceOperationOutcome.Unavailable : outcome);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (!IsCurrentSaveOwner(owners, expectedOwner, ownerLease)) return Refused();
            if (TryGetPath(expectedOwner.Owner, id) is not { } path
                || !TrySecureExistingWorkspaceDirectory(expectedOwner.Owner)) return Refused(WorkspaceOperationOutcome.Missing);
            using var operation = AcquireWorkspaceOperation(expectedOwner.Owner, path, recoverStaleTempFiles: false);
            var read = ReadGearWorkspaceUnderLease(expectedOwner.Owner, id, path, owners, ownerLease,
                expectedOwner, out var ledger, out var environment);
            using var current = environment;
            if (!read.Success || read.Value is not { } saved) return Refused(read.Outcome);
            if (expectedContentRevision <= 0 || saved.ContentRevision != expectedContentRevision
                || saved.ContentRevision == long.MaxValue) return Refused(WorkspaceOperationOutcome.Conflict);
            var original = ReadPrivateRecord(path);
            if (HasPendingNaturalRecoveryMutation(path, original)) return Refused(WorkspaceOperationOutcome.Conflict);
            string before = CharacterCreationFinalizationDigest.Compute(original);
            string? slot = ReadContinuationSlotUnderLease(path);
            var envelope = saved.Document.PayloadEnvelope;
            var codec = unboundCodecs.Resolve(envelope.RulesetId);
            if (current is not null)
            {
                if (saved.Document.Format != WorkspaceDocumentFormat.NativeXml
                    || envelope.RulesetId != "sr5" || envelope.SchemaVersion != 1
                    || envelope.PayloadKind is not ("workspace" or "sr5/chum5-xml"))
                    return Refused(WorkspaceOperationOutcome.Corrupt);
                envelope = envelope with { PayloadKind = "sr5/chum5-xml" };
                codec = new Sr5WorkspaceCodec(_retainedCharacterQueries!,
                    new XmlCharacterSectionQueries(new CharacterSectionService(WizardSources(current, cancellationToken))),
                    new XmlCharacterMetadataCommands(new CharacterFileService()));
            }
            var updated = codec.UpdateMetadata(envelope, command);
            _ = codec.ParseSummary(updated);
            if (!codec.Validate(updated).IsValid) return Refused(WorkspaceOperationOutcome.Corrupt);
            if (codec.ParseSection("profile", updated) is not CharacterProfileSection profile)
                return Refused(WorkspaceOperationOutcome.Corrupt);
            // Preserve all envelope identity, auxiliary history and nonmetadata bytes supplied by Core.
            var replacement = saved.Document with { State = saved.Document.State with { Payload = updated.Payload } };
            var proposed = saved with { Document = replacement, ContentRevision = saved.ContentRevision + 1 };
            var record = BuildPersistedRecord(replacement, proposed.ContentRevision, proposed.SavedRevision,
                saved.LocalHistory!, ledger, saved.DelegatedGmHistorySegmentStarts);
            Action retainedFence = () => { };
            if (current is not null)
            {
                var readmission = current.Execution.ReadmitProposedCurrentEnvironment(saved, current.Capture,
                    _retainedCharacterQueries!, proposed, cancellationToken);
                if (readmission.AfterCapture is not { } capture || readmission.AfterExecution is not { } execution
                    || readmission.Blockers.Count != 0) return Refused();
                if (!IsValidAuxiliaryState(id, proposed.ContentRevision, replacement.AuxiliaryState, current.Recovery))
                    return Refused();
                current.RetainEditCapture(capture);
                var continuation = new WorkspaceContinuationSnapshot(expectedOwner.Owner.NormalizedValue,
                    new(id, proposed.Document, proposed.LastUpdatedUtc, proposed.ContentRevision, proposed.SavedRevision), []);
                record = record with { RecordSchemaVersion = RetainedWorkspaceRecordSchemaVersion,
                    RetainedRuleSources = current.Record.RetainedRuleSources! with {
                        References = current.Recovery.SnapshotReferences(),
                        CurrentEnvironment = WorkspacePrivateRuleSourceClosure.DescribeCurrentEnvironment(continuation,
                            capture, execution.ExecutionProfile, execution.ExecutionProfileFingerprint, []) } };
                retainedFence = () => {
                    current.ValidateFinalFence();
                    if (!execution.Revalidate(proposed, capture, _retainedCharacterQueries!))
                        throw new IOException("Metadata proposed current environment changed.");
                };
            }
            void Fence()
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsCurrentSaveOwner(owners, expectedOwner, ownerLease)
                    || File.GetLastWriteTimeUtc(path) != saved.LastUpdatedUtc.UtcDateTime
                    || ReadContinuationSlotUnderLease(path) != slot
                    || CharacterCreationFinalizationDigest.Compute(ReadPrivateRecord(path)) != before)
                    throw new IOException("Metadata owner, continuation or original record changed.");
                retainedFence();
            }
            // Reuse the exact-record admission used by typed metadata edits. It checks both
            // the original snapshot and the newly admitted complete retained environment.
            using var admission = new WizardWriteAdmission(this, path, record, Fence);
            Fence();
            WriteRecordAtomically(path, record, WorkspaceWriteDisposition.ReplaceExisting,
                beforeTargetReplace: () => admission.Validate(record));
            return new(true, new(profile, proposed.ContentRevision, proposed.SavedRevision), null, WorkspaceOperationOutcome.Success);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (IsRetainedRuleSourceFailure(error)) { return Refused(); }
    }
}
