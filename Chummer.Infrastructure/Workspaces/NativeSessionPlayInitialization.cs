using System.Xml;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Infrastructure.Workspaces;

// Used only before an empty journal creates its first origin. This retains the
// actual native save and selected rules; it never sets damage or repairs history.
internal static class NativeSessionPlayInitialization
{
    internal static void ValidateNativeSavedRunner(WorkspaceStoredDocument saved)
    {
        Conflict(saved.ContentRevision > 0 && saved.ContentRevision == saved.SavedRevision
            && saved.Document.State.RulesetId == "sr5", "session-initial-clean-save-required");
        Conflict(saved.LocalHistory is { ImportedThroughRevision: 0, LastRestore: null, LocalAdoption: null } history
            && history.IsValid(saved.ContentRevision), "session-initial-native-history-required");
        var state = saved.Document.AuxiliaryState;
        var bootstrap = state.CharacterCreationFinalizationArchive?.State.CharacterCreationBootstrapBinding;
        Conflict(bootstrap is { RulesetId: "sr5" } && bootstrap.WorkspaceId == saved.Id
            && state.CharacterCreationFinalizationReceipts is { Count: 1 } receipts
            && receipts[0].Receipt is { CharacterCreated: true } finalized
            && finalized.WorkspaceId == saved.Id && finalized.ContentRevision <= saved.SavedRevision,
            "session-initial-native-finalization-required");
        // The ordinary store read already validates the archive and all receipt
        // chains. Explicit scalars are additionally required here: neither a
        // native marker nor a zero-defaulted projection establishes wounds.
        using var reader = XmlReader.Create(new StringReader(saved.Document.Content.TrimStart('\uFEFF')),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var root = XElement.Load(reader);
        Conflict(root.Name == "character" && root.Element("created")?.Value.Equals("true", StringComparison.OrdinalIgnoreCase) == true,
            "session-initial-career-required");
        Conflict(root.Element("physicalcmfilled") is not null && root.Element("stuncmfilled") is not null,
            "session-initial-saved-damage-required");
        SessionPlayInitialConditionSource5412.ValidateScalars(root);
    }

    internal static WorkspaceContinuationRestoreReceipt? Retain(FileWorkspaceStore store, IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, CharacterWorkspaceId id,
        ICharacterSourceDataResolver sources, FileWorkspaceStore.InitialNativePlayProjection1414? initialRead = null)
    {
        // Guard the original lease before observing the ID's saved record, and
        // keep that same synchronous guard through capture and publication.
        using var guarded = new GuardedNativeLease(owners, expected, lease);
        return store.EnrollInitialNativePlaySources(owners, expected, guarded, id, sources, initialRead);
    }

    internal static WorkspaceContinuationRestoreReceipt Retain(FileWorkspaceStore store, IOwnerContextLeaseAccessor owners,
        OwnerContextStamp expected, IOwnerContextLease lease, WorkspaceStoredDocument saved,
        ICharacterSourceDataResolver sources, ICharacterFileQueries queries,
        FileWorkspaceStore.InitialNativePlayProjection1414? initialRead = null)
    {
        using var projections2354 = Xml.FileSystemCharacterSourceDataResolver.BeginCaptureProjections2354();
        ValidateNativeSavedRunner(saved);
        using var guarded = new GuardedNativeLease(owners, expected, lease);
        return store.EnrollExistingNativePlaySources(owners, expected, guarded, saved, sources, queries, initialRead);
    }

    // The complete selected installation is captured by the same portable factory
    // as export. This is source custody only; the store admits its own exact record.
    internal static CharacterCreationRuleSourceCapture Capture(WorkspaceStoredDocument saved,
        ICharacterSourceDataResolver selected, string profile)
    {
        var export = selected is ICharacterRetainedSettingsExportSource producer
            ? producer.ForCompleteSourceExport() : selected;
        using var scope = (export as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
        if ((scope ?? export) is not ICharacterCreationRuleSourceCapture collector)
            throw new WorkspaceCurrentRuleEnvironmentUnavailableException(["current-rule-environment-capture-unavailable"]);
        using var validation = Xml.FileSystemCharacterSourceDataResolver.BeginPortableCaptureValidation(selected, collector);
        if (!collector.TryCaptureChummer5aRuleSources(saved.Document.Content, profile, out var capture, out var diagnostics)
            || capture is null)
        {
            var blockers = diagnostics.Select(value => value.MessageKey).Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!).Distinct(StringComparer.Ordinal).ToArray();
            throw new WorkspaceCurrentRuleEnvironmentUnavailableException(blockers.Length == 0
                ? ["current-rule-environment-method-or-profile-unavailable"] : blockers);
        }
        if (capture.CompatibilityProfile != profile
            || !validation.TryRestore(capture, saved.Document.Content, default, out var restored) || restored is null
            || restored.CompatibilityProfile != profile)
            throw WorkspacePrivateRuleSourceClosure.Rejected();
        return restored;
    }

    // Keep the restore outcome at the first Play read boundary. In particular,
    // an uncertain publication is not an ordinary stale review. Never replay
    // capture here, and never expose provider/blocker text as a session code.
    internal static string CaptureFailureCode(WorkspaceContinuationRestoreResult result)
        => result.Blockers?.Contains("restore-outcome-requires-recovery") == true
            ? "session-initial-source-capture-recovery-required"
            : result.Outcome switch
            {
                WorkspaceContinuationRestoreOutcome.ReviewExpired => "session-initial-source-capture-expired",
                WorkspaceContinuationRestoreOutcome.Conflict => "session-initial-source-capture-conflict",
                WorkspaceContinuationRestoreOutcome.Canceled => "session-initial-source-capture-canceled",
                WorkspaceContinuationRestoreOutcome.Rejected => "session-initial-source-capture-rejected",
                WorkspaceContinuationRestoreOutcome.ReviewConsumed => "session-initial-source-capture-review-consumed",
                WorkspaceContinuationRestoreOutcome.RecoveryProofMissing => "session-initial-source-capture-proof-missing",
                WorkspaceContinuationRestoreOutcome.Applied => "session-initial-source-capture-proof-missing",
                WorkspaceContinuationRestoreOutcome.AlreadyCurrent => "session-initial-source-capture-already-current",
                WorkspaceContinuationRestoreOutcome.Recovered => "session-initial-source-capture-recovered",
                WorkspaceContinuationRestoreOutcome.Available => "session-initial-source-capture-not-applied",
                _ => "session-initial-source-capture-unavailable"
            };


    private sealed class GuardedNativeLease(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease original) : IOwnerContextLease
    {
        private readonly int _thread = Environment.CurrentManagedThreadId;
        private bool _active = true;
        public OwnerContextStamp Stamp => _active && Environment.CurrentManagedThreadId == _thread
            && expected.IsValid && owners.Capture() == expected && original.Stamp == expected ? expected : default;
        public void Dispose() => _active = false;
    }
}
