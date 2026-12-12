#if CORE_PLAY_JOURNAL_UPGRADE
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Chummer.Application.Characters;
using Chummer.Application.Content;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using Chummer.Contracts.Trackers;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;
using Chummer.Infrastructure.Workspaces;
using static Chummer.Application.Session.SessionPlayEncoding;

return Probe.Run(args);

internal static class Probe
{
    private const string Note = "Synthetic retained journal: keep the original note exactly.";
    private const string Operation = "retained-operation";
    private static readonly OwnerScope Owner = OwnerScope.LocalSingleUser;
    private static readonly List<string> Failures = [];
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private sealed record Expected(string CharacterId, string Kind, int? RemainingEdge,
        SessionPatchRequest Request, SessionPlayOperationResult Result, string AuthorityDigest);

    public static int Run(string[] args)
    {
        try
        {
            var (mode, root, kind, source, catalog) = (args[0], args[1], args[2], args[3], args[4]);
            if (mode == "create") Create(root, kind, source, catalog);
            else Verify(root, source, catalog);
        }
        catch (Exception ex) { Fail("unhandled", ex.ToString()); }
        Console.WriteLine(JsonSerializer.Serialize(new { failures = Failures }, JsonOptions));
        return Failures.Count == 0 ? 0 : 1;
    }

    private static string Diagnostic(string source)
    {
        string text = File.ReadAllText(Path.Combine(source, "Chummer.Application/Session/WorkspaceSessionPlayAuthorityResolver.cs"));
        // The successor resolver shares its durable diagnostic with the journal comparator.
        // Read the compiled diagnostic used by this resolver when exercising the synthetic note.
        if (text.Contains("diagnostics.Add(SessionPlayAuthorityDiagnostics.Consumption);", StringComparison.Ordinal))
        {
            var owner = typeof(WorkspaceSessionPlayAuthorityResolver).Assembly
                .GetType("Chummer.Application.Session.SessionPlayAuthorityDiagnostics", throwOnError: true)!;
            var field = owner.GetField("Consumption", BindingFlags.Static | BindingFlags.NonPublic);
            return field?.GetValue(null) is SessionPlayDiagnostic diagnostic
                && diagnostic.Code == "consumption-authority-unavailable" && diagnostic.Capability == "consumables"
                ? diagnostic.Message
                : throw new InvalidDataException("Compiled consumption diagnostic unavailable.");
        }
        var match = Regex.Match(text, "new\\(\"consumption-authority-unavailable\", \"consumables\", \"([^\"]+)\"\\)");
        if (!match.Success) throw new InvalidDataException("Retained source diagnostic not found.");
        return match.Groups[1].Value;
    }

    private static SessionPlayAuthority Synthetic(string source)
    {
        var value = new SessionPlayAuthority(new(Owner.NormalizedValue,
            new("synthetic-note-runner", "1", "sr5", "synthetic-runtime"), "synthetic-source", ""),
            [new("edge", TrackerCategories.Resource, "Edge", 3, 0, 3, []),
             new("physical", TrackerCategories.Condition, "Physical", 0, 0, 10, []),
             new("stun", TrackerCategories.Condition, "Stun", 0, 0, 10, [])],
            new([new("BOD", 4), new("WIL", 4)], [], null, 6, 4, 4, 4, 6m, null), true, [],
            [new("consumption-authority-unavailable", "consumables", Diagnostic(source))]);
        return Sign(value);
    }

    private static SessionPlayAuthority Sign(SessionPlayAuthority value)
    {
        value = value with { Binding = value.Binding with { AuthorityDigest = "" } };
        return value with { Binding = value.Binding with { AuthorityDigest = Digest(value) } };
    }

    private static void Create(string root, string kind, string source, string catalog)
    {
        Directory.CreateDirectory(root);
        SessionPlayAuthority authority;
        if (kind == "edge")
        {
            if (!Directory.Exists(Path.Combine(root, "workspace")))
                CreateFinalizedWorkspace(Path.Combine(root, "workspace"));
            authority = ResolveFinalized(root, catalog);
            Check(authority.Trackers.Any(t => t.TrackerId == "edge" && t.DefaultValue > 0), "finalized source has Edge");
        }
        else authority = Synthetic(source);
        var id = authority.Binding.Version.CharacterId;
        var play = Service(root, authority);
        var opened = play.GetCharacterProjection(Owner, id);
        RequireSuccess(opened.Failure, "old writer opens");
        var frame = opened.Payload!.Overlay;
        var payload = kind == "edge"
            ? new Dictionary<string, RulesetCapabilityValue> { ["trackerId"] = new("string", StringValue: "edge"), ["amount"] = new("integer", IntegerValue: 1) }
            : new Dictionary<string, RulesetCapabilityValue> { ["text"] = new("string", StringValue: Note) };
        var request = new SessionPatchRequest(frame.OverlayId, frame.BaseCharacterVersion,
            [new("retained-event", frame.OverlayId, frame.BaseCharacterVersion, "synthetic-device", Owner.NormalizedValue,
                1, kind == "edge" ? SessionEventTypes.ResourceSpend : SessionEventTypes.NoteAppend,
                payload, DateTimeOffset.UnixEpoch)]) { OperationId = Operation };
        var applied = play.ApplyCharacterPatches(Owner, id, request);
        RequireSuccess(applied.Failure, "old writer applies");
        var result = new FileSessionLedgerStore(root).Inspect(Owner, id, r => r!.ReadOperations().Single().Result!);
        int? edge = kind == "edge" ? applied.Payload!.Trackers.Single(t => t.Definition.TrackerId == "edge").CurrentValue : null;
        if (kind == "edge") Check(edge == authority.Trackers.Single(t => t.TrackerId == "edge").DefaultValue - 1,
            "old writer spent exactly one Edge");
        File.WriteAllText(Path.Combine(root, "expected.json"), JsonSerializer.Serialize(new Expected(id, kind, edge, request, result, authority.Binding.AuthorityDigest), Json));
        File.WriteAllText(Path.Combine(root, "authority.json"), JsonSerializer.Serialize(authority, Json));
        Console.WriteLine($"PASS create {kind}: {id}, Edge={edge}, authority={authority.Binding.AuthorityDigest}");
    }

    private static void Verify(string root, string source, string catalog)
    {
        var expected = JsonSerializer.Deserialize<Expected>(File.ReadAllText(Path.Combine(root, "expected.json")), Json)!;
        var before = JournalFiles(root);
        var authority = expected.Kind == "edge" ? ResolveFinalized(root, catalog) : Synthetic(source);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var play = Service(root, authority); // each pass has a fresh store and service
            var projection = play.GetCharacterProjection(Owner, expected.CharacterId);
            Check(projection.Failure is null, $"fresh projection {attempt}: {projection.Failure?.Code}");
            if (projection.Payload is { } dashboard) CheckFrame(dashboard.Overlay, expected, "projection");
            var recovered = play.RecoverCharacterOperation(Owner, expected.CharacterId, Operation);
            Check(recovered.Failure is null, "recover original finalized operation");
            if (recovered.Payload is { } receipt)
                Check(JsonSerializer.Serialize(receipt, Json) == JsonSerializer.Serialize(expected.Result, Json), "exact original receipt");
            var duplicate = play.ApplyCharacterPatches(Owner, expected.CharacterId, expected.Request);
            Check(duplicate.Failure is null, $"retry acknowledged operation: {duplicate.Failure?.Code}");
            if (duplicate.Payload is { } repeated) CheckFrame(repeated, expected, "retry");
            var stored = new FileSessionLedgerStore(root).Inspect(Owner, expected.CharacterId, r => r!.ReadOperations());
            Check(stored.Count == 1, "one operation, no repeated spend");
            Check(stored.Single().Result is { } original && JsonSerializer.Serialize(original, Json) == JsonSerializer.Serialize(expected.Result, Json), "stored receipt unchanged");
        }
        Reject(root, expected, authority with { Binding = authority.Binding with { OwnerId = "different-owner" } }, "owner");
        Reject(root, expected, authority with { Binding = authority.Binding with { Version = authority.Binding.Version with { CharacterId = "different-runner" } } }, "runner");
        Reject(root, expected, authority with { Binding = authority.Binding with { Version = authority.Binding.Version with { RulesetId = "sr6" } } }, "ruleset");
        Reject(root, expected, authority with { Binding = authority.Binding with { Version = authority.Binding.Version with { RuntimeFingerprint = "different-runtime" } } }, "runtime");
        Reject(root, expected, authority with { Binding = authority.Binding with { SourceDigest = "different-source" } }, "source");
        Reject(root, expected, authority with { Trackers = authority.Trackers.Select(t => t.TrackerId == "edge" ? t with { DefaultValue = t.DefaultValue - 1 } : t).ToArray() }, "mechanical authority");
        Check(before == JournalFiles(root), "all journal paths, bytes, lengths, and write timestamps unchanged");
        Console.WriteLine($"VERIFY {expected.Kind}: {Failures.Count} failure(s), old={expected.AuthorityDigest}, current={authority.Binding.AuthorityDigest}");
    }

    private static void CheckFrame(SessionOverlaySnapshot frame, Expected expected, string context)
    {
        Check(frame.Play!.History.Count == 1 && frame.Play.History.Single().EventId == "retained-event", context + " original event only");
        if (expected.Kind == "edge") Check(frame.Trackers.Single(t => t.Definition.TrackerId == "edge").CurrentValue == expected.RemainingEdge, context + " remaining Edge");
        else Check(frame.Notes.SequenceEqual(new[] { Note }), context + " original note");
    }

    private static void Reject(string root, Expected expected, SessionPlayAuthority value, string name)
    {
        var result = Service(root, Sign(value)).GetCharacterProjection(Owner, expected.CharacterId);
        Check(result.Failure?.Code is "resolved-owner-character-edition-mismatch"
                or "canonical-base-or-runtime-changed" or "session-continuation-custody-unavailable",
            "reject changed " + name + ": " + result.Failure?.Code);
    }

    private static DurableSessionPlayService Service(string root, SessionPlayAuthority authority)
        => new(new FileSessionLedgerStore(root), new FixedAuthority(authority));
    private sealed class FixedAuthority(SessionPlayAuthority value) : ISessionPlayAuthorityResolver
    { public SessionPlayAuthority Resolve(OwnerScope owner, string characterId) => value; }
    private sealed class Runtime : IActiveRuntimeStatusService
    { public ActiveRuntimeStatusProjection? GetActiveProfileStatus(OwnerScope owner, string? rulesetId = null) => new("profile", "Profile", "sr5", "retained-runtime", "installed"); }
    private sealed class Profiles : ISessionProfileSelectionStore
    {
        public SessionProfileBinding? Get(OwnerScope owner, string characterId) => null;
        public IReadOnlyList<SessionProfileBinding> List(OwnerScope owner) => [];
        public SessionProfileBinding Upsert(OwnerScope owner, SessionProfileBinding binding) => throw new NotSupportedException();
    }

    private static SessionPlayAuthority ResolveFinalized(string root, string catalog)
    {
        var sources = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(catalog, catalog, null));
        var queries = new XmlCharacterFileQueries(new CharacterFileService());
        var workspace = FileWorkspaceStore.CreateWithRetainedRuleSources(Path.Combine(root, "workspace"), queries);
        var stored = workspace.List().Single();
        var saved = workspace.Get(stored.Id).Value!;
        Check(saved.Document.State.Payload.Contains("<created>True</created>", StringComparison.OrdinalIgnoreCase), "persisted finalized SR5 character");
        return new WorkspaceSessionPlayAuthorityResolver(null!, new Runtime(), new Profiles(), sources)
            .ResolveObserved5262(Owner, saved.Id.Value, saved, sources, true);
    }

    private static void CreateFinalizedWorkspace(string destination)
    {
        var type = Assembly.Load("Chummer.Tests").GetType("Chummer.Tests.CharacterCreationFinalizationServiceTests+ReadyContext", true)!;
        var method = type.GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!;
        var arguments = method.GetParameters().Select(p => p.Name == "includeGearReview" ? (object)true : p.DefaultValue).ToArray();
        using var fixture = (IDisposable)method.Invoke(null, arguments)!;
        T Property<T>(string name) => (T)type.GetProperty(name)!.GetValue(fixture)!;
        var finalizer = Property<ICharacterCreationFinalizationService>("Finalizer");
        var id = Property<CharacterWorkspaceId>("WorkspaceId");
        var state = finalizer.Load(new(id)).Value!;
        var cash = state.StartingCashSource is { } cashSource ? new CharacterCreationStartingCashChoice(cashSource.AuthorityDigest, cashSource.Dice) : null;
        var review = finalizer.Review(new(state.Binding) { StartingCash = cash }).Value!;
        if (!review.CanConfirm) throw new InvalidDataException("Real SR5 finalization did not authorize confirmation.");
        var result = finalizer.Confirm(new(state.Binding, review.PreviewDigest, review.Plan!.PlanDigest, "journal-upgrade-finalization", true) { StartingCash = cash });
        if (result.Outcome != CharacterCreationFinalizationOutcomes.Applied) throw new InvalidDataException("Real finalization failed: " + result.Outcome);
        var from = Property<string>("Directory");
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static string JournalFiles(string root) => JsonSerializer.Serialize(Directory.EnumerateFiles(Path.Combine(root, "session-play-v1"), "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(p => new { path = Path.GetRelativePath(root, p), hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))), length = new FileInfo(p).Length, written = File.GetLastWriteTimeUtc(p).Ticks }));
    private static void RequireSuccess(SessionPlayFailure? failure, string context)
    { if (failure is not null) throw new InvalidDataException(context + ": " + failure.Code); }
    private static void Check(bool success, string context) { if (!success) Fail(context); }
    private static void Fail(string context, string? detail = null) { Failures.Add(context); Console.WriteLine("FAIL " + context + (detail is null ? "" : ": " + detail)); }
}
#endif
