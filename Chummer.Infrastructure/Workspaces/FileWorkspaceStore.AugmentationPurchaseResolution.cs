using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore : ICharacterAugmentationPurchaseResolutionCapability
{
    private const string AugmentationNoEffectSchema = "chummer.sr5-career-augmentation-purchase.no-effect.v1";
    private const string AugmentationNoEffectSuffix = ".augmentation-no-effect.";
    private const int MaximumAugmentationNoEffectBytes = 16 * 1024;
    private const int MaximumAugmentationNoEffectDecisions = 1024;

    private sealed record AugmentationNoEffectDecision(string Schema, string IncarnationId,
        CharacterAugmentationPurchaseCommand Command, string DecisionDigest);

    public bool TryFinalizeUnappliedAugmentationPurchase(
        OwnerScope owner, CharacterWorkspaceId workspaceId, string expectedIncarnationId,
        CharacterAugmentationPurchaseCommand command,
        ICharacterAugmentationPurchaseAuthority authority,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(authority);
        cancellationToken.ThrowIfCancellationRequested();
        // This decision must survive a reboot. Process-only directory durability
        // cannot prove that a late writer will still observe the fence.
        if ((!OperatingSystem.IsAndroid() && !OperatingSystem.IsLinux())
            || string.IsNullOrEmpty(expectedIncarnationId)
            || (!owner.IsLocalSingleUser && IsInvalidScopedOwner(owner))
            || !ValidAugmentationResolutionCommand(command)
            || command.Binding.OwnerId != owner.NormalizedValue || command.Binding.WorkspaceId != workspaceId.Value)
            return false;
        // Detach the only mutable command collection before validation and persistence.
        command = command with { NewInstanceIds = command.NewInstanceIds.ToArray() };
        if (!ValidAugmentationResolutionCommand(command)) return false;
        string? path = TryGetPath(owner, workspaceId);
        if (path is null) return false;
        try
        {
            if (!TrySecureExistingWorkspaceDirectory(owner, recoverStaleTempFiles: false)) return false;
            using WorkspaceOperationLease operation = AcquireWorkspaceOperation(owner, path, cancellationToken: cancellationToken);
            var read = ReadWorkspaceUnderLease(owner, workspaceId, path, out _);
            if (!read.Success || read.Value is not { LocalHistory: { } history } saved
                || !history.IsValid(saved.ContentRevision) || history.IncarnationId != expectedIncarnationId
                || !TryReadAugmentationLedger(saved.Document.Content, saved.ContentRevision, out var ledger, workspaceId.Value)
                || ledger.ContainsKey(command.Binding.OperationId))
                return false; // Any positive or conflicting receipt prevents a negative decision.
            string decisionPath = AugmentationNoEffectDecisionPath(path, command.Binding.OperationId);
            if (AugmentationNoEffectDecisionExists(decisionPath))
                return VerifyAugmentationNoEffectDecision(decisionPath, history.IncarnationId, command, cancellationToken);

            if (saved.SavedRevision != saved.ContentRevision || saved.ContentRevision != command.ExpectedContentRevision
                || saved.ContentRevision == long.MaxValue
                || CharacterCyberwarePurchaseRules.ComputeCharacterDigest(saved.Document.Content) != command.ExpectedCharacterDigest)
                return false;
            // Validate against the actual authority without materializing or applying a purchase.
            var prepared = authority.PrepareAugmentation(saved.Document.Content, saved.ContentRevision, command.Selection.Kind);
            if (!prepared.Exact || prepared.Kind != command.Selection.Kind || prepared.ContentRevision != saved.ContentRevision
                || prepared.CharacterXml != saved.Document.Content || prepared.CharacterDigest != command.ExpectedCharacterDigest
                || prepared.CatalogDigest != command.ExpectedCatalogDigest || prepared.SettingsProfileId != command.ExpectedSettingsProfileId)
                return false;
            var quote = authority.QuoteAugmentation(prepared, command.Selection);
            if (!quote.Allowed || quote.Selection != command.Selection || quote.QuoteDigest != command.ExpectedQuoteDigest)
                return false;
            var root = XDocument.Parse(saved.Document.Content).Root;
            if (root?.Name != "character") return false;
            var newIds = command.NewInstanceIds.Append(command.NewExpenseId).ToHashSet();
            if (root.Descendants().Any(node => node.Name.NamespaceName.Length == 0
                    && node.Name.LocalName is "guid" or "id"
                    && Guid.TryParse(node.Value, out Guid id) && newIds.Contains(id)))
                return false;

            var decision = new AugmentationNoEffectDecision(AugmentationNoEffectSchema, history.IncarnationId, command, string.Empty);
            decision = decision with { DecisionDigest = AugmentationLedgerDigest(decision) };
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(decision);
            if (bytes.Length > MaximumAugmentationNoEffectBytes
                || Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!, Path.GetFileName(path) + AugmentationNoEffectSuffix + "*")
                    .Take(MaximumAugmentationNoEffectDecisions).Count() >= MaximumAugmentationNoEffectDecisions)
                return false;
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfLinkOrReparsePoint(decisionPath, "augmentation no-effect decision");
            // Exclusive, no-clobber publication under the same lease as commit.
            // A crash mid-write intentionally leaves a blocking, unverifiable file.
            // Never prune these files on acknowledgement, retry or write failure.
            using (var stream = OpenNewSecureFile(decisionPath, FileAccess.Write, FileShare.None, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            return VerifyAugmentationNoEffectDecision(decisionPath, history.IncarnationId, command, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or XmlException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    private static string AugmentationNoEffectDecisionPath(string workspacePath, Guid operationId)
        => workspacePath + AugmentationNoEffectSuffix + operationId.ToString("N");

    private static bool AugmentationNoEffectDecisionExists(string path)
    {
        // File.Exists hides access errors and directories. Neither may authorize a commit.
        try
        {
            if (new FileInfo(path).LinkTarget is not null) return true;
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException) { return false; }
    }

    private bool VerifyAugmentationNoEffectDecision(string path, string incarnationId,
        CharacterAugmentationPurchaseCommand command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfLinkOrReparsePoint(path, "augmentation no-effect decision");
        using var stream = OpenSecureFile(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, FileOptions.WriteThrough);
        if (stream.Length is <= 0 or > MaximumAugmentationNoEffectBytes) return false;
        byte[] bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        var decision = JsonSerializer.Deserialize<AugmentationNoEffectDecision>(bytes);
        if (decision is null || decision.Schema != AugmentationNoEffectSchema || decision.IncarnationId != incarnationId
            || decision.Command is null || JsonSerializer.Serialize(decision.Command) != JsonSerializer.Serialize(command)
            || decision.DecisionDigest != AugmentationLedgerDigest(decision with { DecisionDigest = string.Empty })
            // Reject unknown/duplicate/missing fields, trailing bytes and noncanonical encodings.
            || !bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(decision)))
            return false;
        cancellationToken.ThrowIfCancellationRequested();
        // Retry durability too: a prior call may have failed after publication.
        stream.Flush(flushToDisk: true);
        // Use the existing architecture-specific open flags and the OS-provisioned
        // Android application directory as the upper boundary for fsync.
        FlushRuleUpdateDirectory(Path.GetDirectoryName(path)!);
        return true;
    }

    private static bool ValidAugmentationResolutionCommand(CharacterAugmentationPurchaseCommand command)
        => command.Binding is not null && !string.IsNullOrWhiteSpace(command.Binding.OwnerId)
            && !string.IsNullOrWhiteSpace(command.Binding.WorkspaceId) && command.Binding.OperationId != Guid.Empty
            && command.Selection is { } selection && Enum.IsDefined(selection.Kind)
            && selection.SourceId != Guid.Empty && selection.GradeId != Guid.Empty && selection.SourceId != selection.GradeId
            && selection.Quantity > 0 && command.NewInstanceIds is not null
            && command.NewInstanceIds.Count == selection.Quantity
            && command.NewInstanceIds.Count <= MaximumAugmentationNoEffectBytes / 36
            && command.NewInstanceIds.Append(command.NewExpenseId).All(id => id != Guid.Empty && id != selection.SourceId && id != selection.GradeId)
            && command.NewInstanceIds.Append(command.NewExpenseId).Distinct().Count() == command.NewInstanceIds.Count + 1
            && command.ExpectedContentRevision >= 0 && command.ExpectedContentRevision < long.MaxValue
            && command.ExpenseDate.Offset == TimeSpan.Zero && !string.IsNullOrWhiteSpace(command.ExpectedSettingsProfileId)
            && new[] { command.ExpectedCharacterDigest, command.ExpectedCatalogDigest, command.ExpectedQuoteDigest }
                .All(CharacterCyberwarePurchaseRules.IsCanonicalDigest);
}
