using System.Text.Json;
using System.Xml;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore : IWorkspaceLocalRosterMetadataCapability, IWorkspaceLocalAdoptionReadCapability
{
    public CommandResult<IReadOnlyList<WorkspaceListItem>> ListLocalRosterMetadata(
        IOwnerContextAccessor owners, OwnerContextStamp expectedOwner, IOwnerContextLease ownerLease,
        int? maxCount = null, CancellationToken cancellationToken = default)
        => ListRosterMetadata(owners, expectedOwner, ownerLease, expectedOwner.Owner, maxCount, null, cancellationToken);

    public CommandResult<IReadOnlyList<WorkspaceLocalAdoptionCandidate>> ListLocalAdoptionCandidates(
        IOwnerContextAccessor owners, OwnerContextStamp expectedOwner, IOwnerContextLease ownerLease,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (expectedOwner.Owner.UsesLocalSingleUserValue || !IsCurrentDisplayOwner(owners, expectedOwner, ownerLease))
            return new(false, null, "The local runner transfer list is unavailable.", WorkspaceOperationOutcome.Unavailable);
        var rows = new List<WorkspaceLocalAdoptionCandidate>();
        var result = ListRosterMetadata(owners, expectedOwner, ownerLease, OwnerScope.LocalSingleUser, null,
            (row, retained) => rows.Add(new(row, retained
                ? WorkspaceLocalAdoptionCandidateKind.FrozenRulesUnsupported
                : WorkspaceLocalAdoptionCandidateKind.ReviewRequired)), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        // Never expose partial metadata or refusal reasons after a failed observation.
        return result.Success && IsCurrentDisplayOwner(owners, expectedOwner, ownerLease)
            ? new(true, rows.OrderByDescending(row => row.Runner.LastUpdatedUtc).ToArray(), null, WorkspaceOperationOutcome.Success)
            : new(false, null, "The local runner transfer list is unavailable.",
                result.Outcome == WorkspaceOperationOutcome.Success ? WorkspaceOperationOutcome.Unavailable : result.Outcome);
    }

    private CommandResult<IReadOnlyList<WorkspaceListItem>> ListRosterMetadata(
        IOwnerContextAccessor owners, OwnerContextStamp expectedOwner, IOwnerContextLease ownerLease,
        OwnerScope owner, int? maxCount, Action<WorkspaceListItem, bool>? adoptionRow,
        CancellationToken cancellationToken)
    {
        using var timing = StartupActivities8910.StartActivity("roster-local-metadata");
        const string refused = "The local runner roster is unavailable for the current owner.";
        CommandResult<IReadOnlyList<WorkspaceListItem>> Failure() =>
            new(false, null, refused, WorkspaceOperationOutcome.Unavailable);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (!IsCurrentDisplayOwner(owners, expectedOwner, ownerLease)) return Failure();
            owner = owner.IsLocalSingleUser ? OwnerScope.LocalSingleUser : new(owner.NormalizedValue);
            if (!ValidRestoreOwner(owner)) return Failure();
            string directory = GetWorkspaceDirectory(owner);
            if (!TrySecureExistingWorkspaceDirectory(owner, allowLegacyMigration: false, recoverStaleTempFiles: false))
                return IsConfirmedMissingInventoryDirectory(directory)
                    ? new(true, Array.Empty<WorkspaceListItem>(), null, WorkspaceOperationOutcome.Success) : Failure();
            var paths = RunnerPaths(directory);
            List<WorkspaceListItem> rows = [];
            foreach (string path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsCurrentDisplayOwner(owners, expectedOwner, ownerLease)) return Failure();
                var id = new CharacterWorkspaceId(Path.GetFileNameWithoutExtension(path));
                if (TryGetPath(owner, id) is not { } canonical
                    || !PathComparer.Equals(Path.GetFullPath(path), canonical)) return Failure();
                using var operation = AcquireWorkspaceOperation(owner, canonical, recoverStaleTempFiles: false);
                byte[] before = ReadRosterBytes(canonical);
                using var json = JsonDocument.Parse(before);
                var record = json.RootElement;
                RequireUniqueRosterObject(record);
                // Read only the existing persisted identity envelope. In particular,
                // do not deserialize auxiliary receipts, open retained sources, run
                // catalogs or migrate a record merely to display its saved label.
                int version = record.TryGetProperty("RecordSchemaVersion", out var schema) && schema.ValueKind != JsonValueKind.Null
                    ? schema.GetInt32() : 0;
                if (version < 0 || version > Sr6CareerAttributeRecordSchemaVersion) return Failure();
                long content = record.TryGetProperty("ContentRevision", out var revision) && revision.ValueKind != JsonValueKind.Null
                    ? revision.GetInt64() : version < 2 ? 1 : 0;
                long saved = record.TryGetProperty("SavedRevision", out var checkpoint) && checkpoint.ValueKind != JsonValueKind.Null
                    ? checkpoint.GetInt64() : version < 2 ? 1 : -1;
                if (content <= 0 || saved < 0 || saved > content) return Failure();
                WorkspaceLocalHistory? history = null;
                if (record.TryGetProperty("LocalHistory", out var local) && local.ValueKind != JsonValueKind.Null)
                {
                    RequireUniqueRosterObject(local);
                    history = local.Deserialize<WorkspaceLocalHistory>();
                }
                if (version >= 3 ? history is null || !history.IsValid(content) : history is not null) return Failure();
                if (history?.LocalAdoption is { } adoption
                    && (adoption.OwnerId != owner.NormalizedValue || adoption.WorkspaceId != id)) return Failure();
                if (history?.CreationReservation is { } reservation
                    && (reservation.OwnerId != owner.NormalizedValue || reservation.WorkspaceId != id)) return Failure();
                bool hasRetainedRules = record.TryGetProperty("RetainedRuleSources", out var retained)
                    && retained.ValueKind != JsonValueKind.Null;
                if (hasRetainedRules)
                {
                    RequireUniqueRosterObject(retained);
                    if (history is null || retained.GetProperty("SchemaVersion").GetInt32() != 1
                        || retained.GetProperty("OwnerId").GetString() != owner.NormalizedValue
                        || retained.GetProperty("WorkspaceId").GetString() != id.Value
                        || retained.GetProperty("IncarnationId").GetString() != history.IncarnationId) return Failure();
                }
                string? ruleset, payload;
                if (record.TryGetProperty("Envelope", out var envelope) && envelope.ValueKind != JsonValueKind.Null)
                {
                    RequireUniqueRosterObject(envelope);
                    ruleset = envelope.GetProperty("RulesetId").GetString();
                    string? kind = envelope.GetProperty("PayloadKind").GetString();
                    payload = envelope.GetProperty("Payload").GetString();
                    if (envelope.GetProperty("SchemaVersion").GetInt32() != 1 || HasRosterLegacyPayload(record)
                        || (kind != "workspace" && (ruleset, kind) is not
                            (("sr5", "sr5/chum5-xml") or ("sr4", "sr4/chum4-xml") or ("sr6", "sr6/chum6-xml")))) return Failure();
                }
                else
                {
                    // Legacy labels may be listed without migrating their bytes or
                    // inventing local provenance. Full open still owns migration.
                    if (version >= 3) return Failure();
                    string? xml = RosterString(record, "Xml"), oldContent = RosterString(record, "Content");
                    if (xml is not null && oldContent is not null) return Failure();
                    payload = xml ?? oldContent;
                    ruleset = RosterString(record, "RulesetId") ?? WorkspaceRulesetDetection.Detect(null, payload ?? "");
                }
                if (!TryParseFormat(RosterString(record, "Format"), out _)
                    || ruleset is not ("sr4" or "sr5" or "sr6") || payload is null) return Failure();
                var (name, alias) = ReadRosterLabels(payload);
                var updated = new DateTimeOffset(File.GetLastWriteTimeUtc(canonical), TimeSpan.Zero);
                string? slot = ReadContinuationSlotUnderLease(canonical);
                _faultInjector.OnStage(FileWorkspaceStoreFaultStage.BeforeLocalRosterPublication, canonical, string.Empty);
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsCurrentDisplayOwner(owners, expectedOwner, ownerLease)
                    || !before.AsSpan().SequenceEqual(ReadRosterBytes(canonical))
                    || File.GetLastWriteTimeUtc(canonical) != updated.UtcDateTime
                    || ReadContinuationSlotUnderLease(canonical) != slot) return Failure();
                // Zero revisions deliberately confer no edit/delete/Career authority.
                // Created, statistics and readiness are not inferred from saved XML.
                var row = new WorkspaceListItem(id, new CharacterFileSummary(name, alias, "", "", "", "", 0m, 0m, false),
                    updated, ruleset, HasSavedWorkspace: saved > 0);
                rows.Add(row);
                // The adoption writer rejects every retained manifest: its owner and
                // LocalAdoption binding cannot be rewritten. This is a read-only
                // domain refusal from the actual local record, not from portable XML.
                adoptionRow?.Invoke(row, hasRetainedRules);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!paths.SequenceEqual(RunnerPaths(directory), PathComparer)
                || !IsCurrentDisplayOwner(owners, expectedOwner, ownerLease)) return Failure();
            return new(true, rows.OrderByDescending(row => row.LastUpdatedUtc)
                .Take(maxCount is > 0 ? maxCount.Value : rows.Count).ToArray(), null, WorkspaceOperationOutcome.Success);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or JsonException or XmlException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        { return Failure(); }
    }

    private static string? RosterString(JsonElement record, string name)
        => record.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetString() : null;

    private static bool HasRosterLegacyPayload(JsonElement record)
        => new[] { "Xml", "Content", "RulesetId" }.Any(name =>
            record.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null);

    private static void RequireUniqueRosterObject(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new JsonException();
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (var property in value.EnumerateObject())
            if (!names.Add(property.Name)) throw new JsonException();
    }

    private static byte[] ReadRosterBytes(string path)
    {
        ThrowIfLinkOrReparsePoint(path, "workspace target");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length <= 0 || stream.Length > MaximumRetainedWorkspaceRecordBytes) throw new IOException();
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new IOException();
        return bytes;
    }

    private static (string Name, string Alias) ReadRosterLabels(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) throw new XmlException();
        using var text = new StringReader(xml.TrimStart('\uFEFF'));
        using var reader = XmlReader.Create(text, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = MaximumRetainedWorkspaceRecordBytes,
            IgnoreComments = true, IgnoreProcessingInstructions = true
        });
        reader.MoveToContent();
        if (reader.Name != "character" || reader.NamespaceURI.Length != 0) throw new XmlException();
        string? name = null, alias = null;
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.Depth == 1 && reader.NamespaceURI.Length == 0
                && reader.Name is "name" or "alias")
            {
                bool isName = reader.Name == "name";
                if ((isName ? name : alias) is not null) throw new XmlException();
                string label = reader.ReadElementContentAsString();
                if (label.Length > 1024) throw new XmlException();
                if (isName) name = label; else alias = label;
            }
            else reader.Read();
        }
        return (name ?? string.Empty, alias ?? string.Empty);
    }
}
