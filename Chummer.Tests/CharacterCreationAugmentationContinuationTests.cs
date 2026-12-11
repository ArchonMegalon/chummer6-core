using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Hosting;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Owners = Chummer.Tests.CharacterCreationAttributesServiceTests.AllocationOwners;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationAugmentationContinuationTests
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _admissionStages = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _admissionBlockers = new();
    private System.Diagnostics.ActivityListener? _admissionListener;

    [TestInitialize]
    public void CaptureAdmissionStageNames()
    {
        _admissionListener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) =>
                System.Diagnostics.ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (activity.OperationName == "admission-evaluate") _admissionBlockers.Clear();
                if (activity.OperationName.StartsWith("admission-", StringComparison.Ordinal))
                    _admissionStages.Enqueue(activity.OperationName);
            }
        };
        System.Diagnostics.ActivitySource.AddActivityListener(_admissionListener);
        AppDomain.CurrentDomain.FirstChanceException += CaptureFixedAdmissionBlocker;
    }

    [TestCleanup]
    public void StopAdmissionStageCapture()
    {
        AppDomain.CurrentDomain.FirstChanceException -= CaptureFixedAdmissionBlocker;
        _admissionListener?.Dispose();
    }

    private void CaptureFixedAdmissionBlocker(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs args)
    {
        if (args.Exception is not InvalidDataException) return;
        var activity = System.Diagnostics.Activity.Current;
        while (activity is not null && activity.OperationName != "admission-evaluate") activity = activity.Parent;
        if (activity is null) return;
        string code = FixedAdmissionCode(args.Exception.Message);
        if (code != "unclassified") _admissionBlockers.Enqueue(code);
    }

    // Discard sheet paths, exception prose, source names, IDs and XML. Only the
    // consumers' fixed lower-case blocker tokens may reach assertion output.
    private static string FixedAdmissionCode(string message)
    {
        const string ownerClosure = "current-imported-career-sheet-owner-closure:";
        if (message.StartsWith(ownerClosure, StringComparison.Ordinal))
        {
            // The owner compiler wraps either a fixed sheet code or one of these
            // literal pre-owner failures. Never emit its XML/path/prose suffix.
            string reason = message[ownerClosure.Length..];
            string nested = reason switch
            {
                "The imported retained evaluation no longer agrees with this source." => "current-owner-evaluation-mismatch",
                "The imported current character and retained sources no longer agree." => "current-owner-retained-archive-mismatch",
                "The imported retained resolution is unavailable." => "current-owner-resolution-unavailable",
                "The saved grade history no longer agrees with its existing receipts." => "current-owner-grade-history-mismatch",
                "The native Priority source context is unavailable." => "current-native-priority-source-unavailable",
                "The native Priority selection does not match its confirmed history and retained sources." => "current-native-priority-history-source-mismatch",
                "The imported prioritytalent, priorityspecial and priorityskills/priorityskill selection must resolve uniquely in retained sources." => "current-imported-priority-selection-unresolved",
                "The imported current observation changed during calculation." => "current-owner-observation-changed",
                "The selected source profile or metatype could not be resolved." => "current-owner-profile-or-metatype-unresolved",
                "This character contains effects or equipment that the sheet read authority cannot yet resolve." => "current-owner-sheet-parser-refused",
                "The selected defensetest is outside the supported portable source penalty shape; defense action authority is unresolved." => "current-owner-defense-policy-unresolved",
                "missing-authority" => "current-owner-authority-missing",
                _ => reason.StartsWith("sheet:", StringComparison.Ordinal) ? FixedAdmissionCode(reason) : "unclassified"
            };
            return ownerClosure[..^1] + "/" + nested;
        }
        string[] parts = message.Split(':');
        string code = parts[0] == "sheet" && parts.Length > 1 ? "sheet-" + parts[1] : parts[0];
        return code.Length <= 160 && (code.StartsWith("sheet-", StringComparison.Ordinal)
                || code.StartsWith("current-", StringComparison.Ordinal))
            && code.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-') ? code : "unclassified";
    }

    [TestMethod]
    public void Finalized_augmentation_profile_diagnostic_preserves_only_fixed_nested_owner_codes()
    {
        const string prefix = "current-imported-career-sheet-owner-closure";
        Assert.AreEqual(prefix + "/sheet-ware-grade-source-unavailable",
            FixedAdmissionCode(prefix + ":sheet:ware-grade-source-unavailable:private/owner/path"));
        Assert.AreEqual(prefix + "/current-native-priority-history-source-mismatch",
            FixedAdmissionCode(prefix + ":The native Priority selection does not match its confirmed history and retained sources."));
        Assert.AreEqual(prefix + "/unclassified", FixedAdmissionCode(prefix + ":private character prose"));
        Assert.AreEqual(prefix + "/unclassified", FixedAdmissionCode(prefix + ":sheet:private owner text:private/path"));
        Assert.AreEqual("current-skills-selected-cyberwares-unsupported",
            FixedAdmissionCode("current-skills-selected-cyberwares-unsupported"));
    }

    [TestMethod]
    public void Finalized_augmentation_profile_parser_probe_observes_swallowed_fault_without_payload()
    {
        const string prefix = "current-imported-career-sheet-owner-closure/";
        Assert.AreEqual(prefix + "current-owner-sheet-parser-refused", FixedAdmissionCode(
            "current-imported-career-sheet-owner-closure:This character contains effects or equipment that the sheet read authority cannot yet resolve."));
        Assert.AreEqual(prefix + "current-owner-defense-policy-unresolved", FixedAdmissionCode(
            "current-imported-career-sheet-owner-closure:The selected defensetest is outside the supported portable source penalty shape; defense action authority is unresolved."));
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var parse = typeof(CharacterSheetDerivedQuery).GetMethod("ParseInSourceOperation6371", flags);
        Assert.IsNotNull(parse);
        // A malformed synthetic document fails before the resolver is touched.
        // Exercise the real parser's catch, not a manufactured exception report.
        // Reflection does not supply omitted optional arguments as a C# call does.
        // Keep the required malformed-document inputs explicit and use the parser's
        // declared defaults for every optional projection, including newer ones.
        var optionalParameters = parse.GetParameters().Skip(4).ToArray();
        Assert.IsTrue(optionalParameters.All(parameter => parameter.HasDefaultValue));
        object?[] arguments = ["<private-sentinel><unclosed>", null, false, null,
            .. optionalParameters.Select(parameter => parameter.DefaultValue)];
        var faults = new List<string>();
        object? result = null;
        CaptureSheetParserFaults(() => result = parse.Invoke(null, arguments), faults);
        Assert.IsTrue(result is CharacterSheetDerivedSection);
        Assert.IsNotNull(((CharacterSheetDerivedSection)result!).UnavailableReason);
        Assert.IsNull(arguments[3], "The failed parser must not return owner values.");
        Assert.IsTrue(faults.Any(code => code.StartsWith(
            "current-sheet-parser-xml-derived-parseinsourceoperation6371-", StringComparison.Ordinal)));
        Assert.IsTrue(faults.All(code => !code.Contains("private-sentinel", StringComparison.Ordinal)
            && code.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')));
        string before = string.Join(",", faults);
        parse.Invoke(null, arguments);
        Assert.AreEqual(before, string.Join(",", faults), "The scoped observer must detach after the hook returns.");
        var unrelated = new List<string>();
        CaptureSheetParserFaults(() =>
        {
            try { throw new InvalidDataException("private-sentinel"); }
            catch (InvalidDataException) { }
        }, unrelated);
        Assert.HasCount(0, unrelated, "Exceptions outside the exact sheet parser are excluded.");
    }

    private static void CaptureSheetParserFaults(Action execute, List<string> codes)
    {
        int thread = Environment.CurrentManagedThreadId;
        void Observe(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs args)
        {
            if (Environment.CurrentManagedThreadId != thread || codes.Count >= 16) return;
            string? kind = args.Exception switch
            {
                InvalidDataException => "invalid-data",
                System.Xml.XmlException => "xml",
                FormatException => "format",
                OverflowException => "overflow",
                DivideByZeroException => "divide-by-zero",
                InvalidOperationException => "invalid-operation",
                ArgumentException => "argument",
                _ => null
            };
            if (kind is null) return;
            // FirstChance runs synchronously before the parser's catch. Use the
            // live stack: the exception's own trace may not be populated yet.
            var frames = new System.Diagnostics.StackTrace(true).GetFrames();
            if (!frames.Any(frame => frame.GetMethod() is { } method
                    && method.DeclaringType == typeof(CharacterSheetDerivedQuery)
                    && method.Name == "ParseInSourceOperation6371")) return;
            foreach (var frame in frames)
            {
                var method = frame.GetMethod();
                string? owner = method?.DeclaringType == typeof(CharacterSheetDerivedQuery) ? "derived"
                    : method?.DeclaringType == typeof(CharacterSheetOwnerGraph) ? "owner" : null;
                if (owner is null || method is null
                    || !method.Name.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9')) continue;
                // Only names from these two compiled types and numeric code
                // locations survive. Never inspect/emit message text, XML,
                // StackTrace.ToString(), file names or runtime argument values.
                string offset = frame.GetILOffset() < 0 ? "unavailable"
                    : frame.GetILOffset().ToString(System.Globalization.CultureInfo.InvariantCulture);
                string location = FormattableString.Invariant(
                    $"line-{Math.Max(0, frame.GetFileLineNumber())}-il-{offset}");
                string code = $"current-sheet-parser-{kind}-{owner}-{method.Name.ToLowerInvariant()}-{location}";
                if (!codes.Contains(code)) codes.Add(code);
                if (codes.Count >= 16) break;
            }
        }
        AppDomain.CurrentDomain.FirstChanceException += Observe;
        try { execute(); }
        finally { AppDomain.CurrentDomain.FirstChanceException -= Observe; }
    }

    private const int MaximumBytes = 16 * 1024 * 1024;

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Private_closure_mundane_Core_baseline_is_canonically_available_before_purchase(bool finalized)
    {
        using var source = ReadyContext.Create(true);
        if (finalized) Finalize(source);
        var closure = Closure(source, new Owners());
        Assert.AreEqual(CurrentCharacterRuleSourceSemantics.ProfileV7,
            closure.InspectCurrentEnvironment()!.ExecutionProfile);
        using var target = new Target(source, retained: true);
        var service = new WorkspacePrivateRuleSourceClosureRestoreService(target.Store, target.Owners, source.Queries);
        using var review = service.Review(target.Owners.Capture(), closure.ExportPrivateBytes(), closure.Binding);
        AssertAvailable(review.Result, source, closure);
    }

    [TestMethod]
    public void Current_mundane_admission_refuses_resealed_attribute_totals_without_a_Core_allocation()
    {
        using var source = ReadyContext.Create(true);
        var saved = source.Store.Get(source.WorkspaceId).Value!;
        var closure = Closure(source, new Owners());
        var decoded = WorkspacePrivateRuleSourceClosure.DecodeForRestore(closure.ExportPrivateBytes(), closure.Binding, source.Queries, default);
        var capture = decoded.Captures[decoded.CurrentEnvironment!.CaptureDigest];
        var draft = saved.Document.AuxiliaryState.CharacterCreationAttributesDraft!;
        var forged = draft with
        {
            Attributes = draft.Attributes.Select(row => row.AttributeId == "CHA" ? row with { Current = row.Current + 1 } : row).ToArray()
        };
        forged = forged with { DraftDigest = CharacterCreationAttributesDraftIntegrity.ComputeDigest(forged) };
        var candidate = saved with
        {
            Document = saved.Document with
            {
                State = saved.Document.State with
                {
                    AuxiliaryState = saved.Document.AuxiliaryState with { CharacterCreationAttributesDraft = forged }
                }
            }
        };
        string before = JsonSerializer.Serialize(saved);
        var rejected = CharacterCurrentRuleEnvironmentAdmission.AdmitCurrentEnvironment(candidate, capture, source.Queries);
        Assert.IsNull(rejected.Execution);
        Assert.IsNotEmpty(rejected.Blockers);
        Assert.AreEqual(before, JsonSerializer.Serialize(source.Store.Get(source.WorkspaceId).Value));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Typed_continuation_preserves_active_or_archived_purchase_and_refuses_imported_replay(bool finalized)
    {
        using var source = ReadyContext.Create(true);
        var owners = new Owners();
        var purchase = Purchase(source, owners);
        if (finalized) Finalize(source);
        var exported = Export(source.Store, owners, source.WorkspaceId);
        using var target = new Target(source);
        var result = Restore(source, target, exported);
        AssertRestored(target, exported, result.Receipt!);
        AssertImportedReplayRejected(source, target, purchase);
        Assert.AreEqual(finalized, target.Read(source.WorkspaceId).Document.AuxiliaryState.CharacterCreationFinalizationArchive is not null);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Existing_target_accepts_newer_historical_rows_in_active_or_finalized_snapshot(bool finalized)
    {
        using var source = ReadyContext.Create(true);
        var owners = new Owners();
        var first = Purchase(source, owners);
        using var target = new Target(source);
        Restore(source, target, Export(source.Store, owners, source.WorkspaceId));
        var second = Purchase(source, owners);
        if (finalized) Finalize(source);
        var newer = Export(source.Store, owners, source.WorkspaceId);
        var result = Restore(source, target, newer);
        AssertRestored(target, newer, result.Receipt!);
        var state = History(target.Read(source.WorkspaceId).Document);
        Assert.HasCount(2, state.CharacterCreationAugmentationReceipts!);
        Assert.AreEqual(first.Preview.Request.OperationId, state.CharacterCreationAugmentationReceipts![0].OperationId);
        Assert.AreEqual(second.Preview.Request.OperationId, state.CharacterCreationAugmentationReceipts[1].OperationId);
        AssertImportedReplayRejected(source, target, first);
        AssertImportedReplayRejected(source, target, second);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Plain_writes_cannot_import_active_or_archived_augmentation_history(bool finalized)
    {
        using var source = ReadyContext.Create(true);
        var owners = new Owners();
        var beforePurchase = Export(source.Store, owners, source.WorkspaceId);
        Purchase(source, owners);
        if (finalized) Finalize(source);
        var purchased = source.Store.Get(source.WorkspaceId).Value!;
        using var empty = new Target(source);
        Assert.IsFalse(empty.Store.CreateWorkspaceDocument(source.WorkspaceId, purchased.Document).Success);
        Assert.AreEqual(WorkspaceOperationOutcome.Missing, empty.Store.Get(source.WorkspaceId).Outcome);
        using var existing = new Target(source);
        Restore(source, existing, beforePurchase);
        var previous = existing.Read(source.WorkspaceId);
        string bytes = File.ReadAllText(existing.RecordPath(source.WorkspaceId));
        Assert.IsFalse(existing.Store.ReplaceWorkspaceDocument(source.WorkspaceId,
            previous.ContentRevision, purchased.Document).Success);
        Assert.AreEqual(bytes, File.ReadAllText(existing.RecordPath(source.WorkspaceId)));
    }

    [TestMethod]
    [DataRow("owner")]
    [DataRow("issuer")]
    [DataRow("target")]
    [DataRow("source-at-replace")]
    public void Restore_admission_mismatch_cannot_publish_augmentation_history(string mismatch)
    {
        using var source = ReadyContext.Create(true);
        var owners = new Owners();
        Purchase(source, owners);
        var exported = Export(source.Store, owners, source.WorkspaceId);
        var fault = new RestoreFault();
        using var target = new Target(source, fault: fault);
        var resolver = new SwitchableResolver(source.Resolver);
        var service = Service(source, target, resolver);
        using var review = service.Review(target.Owners.Capture(), Encode(exported));
        AssertAvailable(review.Result);
        switch (mismatch)
        {
            case "owner":
                target.Owners.Set(new OwnerScope("different-augmentation-owner"));
                break;
            case "issuer":
                service = Service(source, target, resolver);
                break;
            case "target":
                Assert.IsTrue(target.Store.CreateWorkspaceDocument(source.WorkspaceId,
                    new WorkspaceDocument("<character><name>Concurrent target</name><created>False</created></character>", "sr5")).Success);
                break;
            case "source-at-replace":
                fault.AfterFlush = () => resolver.Missing = true;
                break;
        }
        string? before = File.Exists(target.RecordPath(source.WorkspaceId))
            ? File.ReadAllText(target.RecordPath(source.WorkspaceId)) : null;
        var result = service.Confirm(review, true);
        Assert.AreNotEqual(WorkspaceContinuationRestoreOutcome.Applied, result.Outcome, Describe(result));
        if (before is null) Assert.IsFalse(File.Exists(target.RecordPath(source.WorkspaceId)));
        else Assert.AreEqual(before, File.ReadAllText(target.RecordPath(source.WorkspaceId)));
        if (mismatch == "source-at-replace") Assert.AreEqual(1, fault.Flushes, "Exercise the final source fence after staging.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Private_closure_preserves_exact_active_or_archived_ledger_and_import_boundary(bool finalized)
    {
        using var source = ReadyContext.Create(true);
        var owners = new Owners();
        var purchase = Purchase(source, owners);
        if (finalized) Finalize(source);
        AssertPrivateClosure(source, owners, purchase, finalized, Simrig);
    }

    [TestMethod]
    [DataRow(CharacterAugmentationKind.Bioware, "f038260b-f2de-4a9a-9507-5602d0e64a22", "Cat's Eyes", 0,
        "f0a67dc0-6b0a-43fa-b389-a110ba1dd59d", "Standard", 4000, "5.9")]
    [DataRow(CharacterAugmentationKind.Cyberware, "99128200-57f7-4ea1-ba48-7bae7215d6bb", "Taste Booster", 1,
        "75da0ff2-4137-4990-85e6-331977564712", "Alphaware", 3600, "5.84")]
    public void Finalized_ordinary_ware_private_closure_preserves_actual_kind_rating_grade_and_canonical_bytes(
        CharacterAugmentationKind kind, string sourceId, string name, int rating, string gradeId, string grade,
        int cost, string essence)
    {
        using var source = ReadyContext.Create(true);
        var owners = new Owners();
        var expected = new WareCase(kind, Guid.Parse(sourceId), name, rating, Guid.Parse(gradeId), grade, cost,
            decimal.Parse(essence, System.Globalization.CultureInfo.InvariantCulture));
        var purchase = Purchase(source, owners, expected);
        Finalize(source);
        AssertPrivateClosure(source, owners, purchase, true, expected);
        if (rating > 0)
            AssertMalformedOwners(source, Closure(source, owners), "below-source-minimum-rating");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Finalized_effectful_bioware_private_closure_recompiles_source_effects_and_canonical_bytes(bool unarmed)
    {
        using var source = ReadyContext.Create(true, amendSettings: profile =>
        {
            if (!profile.Element("books")!.Elements("book").Any(book => book.Value == "CF"))
                profile.Element("books")!.Add(new XElement("book", "CF"));
        });
        var owners = new Owners();
        var expected = unarmed
            ? new WareCase(CharacterAugmentationKind.Bioware, Guid.Parse("b04871a1-6b7b-4a78-89fc-af8ec69bdd3d"),
                "Bone Density Augmentation", 2, Guid.Parse("c2c6a3cc-c4bf-42c8-9260-868fd44d34ce"), "Alphaware", 12000m, 5.52m,
                Effects: [new("DamageResistance", "", 2m), new("UnarmedDV", "", 1m), new("UnarmedDVPhysical", "", 0m)])
            : new WareCase(CharacterAugmentationKind.Bioware, Guid.Parse("f829a2e5-ab36-499a-8c7d-9bd44a7284f3"),
                "Digester Endosont", 0, Guid.Parse("f0a67dc0-6b0a-43fa-b389-a110ba1dd59d"), "Standard", 10000m, 5.8m,
                "CF", [new("LifestyleCost", "", -10m)]);
        var purchase = Purchase(source, owners, expected);
        Assert.IsNotEmpty(purchase.Preview.Quote.Effects);
        CollectionAssert.AreEqual(expected.Effects!.ToArray(), purchase.Preview.Quote.Effects.ToArray());
        Finalize(source);
        AssertPrivateClosure(source, owners, purchase, true, expected, legacySkillsRefusal: unarmed
            ? "current-skills-saved-improvement-source-unsupported"
            : "current-skills-selected-cyberwares-unsupported");
        AssertMalformedOwners(source, Closure(source, owners), "missing-effect", "duplicate-effect", "forged-effect-value",
            "foreign-effect-owner", "foreign-effect-source", "forged-effect-target", "forged-effect-condition",
            "unknown-effect-type", "effect-attribute", "saved-effect-attribute", "disabled-effect");
        if (unarmed)
            AssertMalformedOwners(source, Closure(source, owners), "flag-value", "flag-child", "flag-attribute",
                "scalar-child", "below-source-minimum-rating");
    }

    private static (CharacterCreationAugmentationPreview Preview, CharacterCreationAugmentationReceipt Receipt) Purchase(
        ReadyContext source, Owners owners, WareCase expected)
    {
        var service = Augmentations(source, source.Store, owners);
        var loaded = service.Load(owners.Capture(), source.WorkspaceId, expected.Kind);
        Assert.IsNotNull(loaded.Value, string.Join("; ", loaded.Blockers));
        var entry = loaded.Value.Catalog.Entries.Single(row => row.SourceId == expected.SourceId);
        Assert.AreEqual(expected.Name, entry.Name);
        Assert.AreEqual(expected.Kind, entry.Kind);
        Assert.AreEqual(expected.Grade, entry.Grades.Single(row => row.Id == expected.GradeId).Name);
        var selection = new CharacterAugmentationPurchaseSelection(expected.Kind, expected.SourceId, expected.GradeId,
            expected.Rating, 1, 0, false, 0, false);
        var preview = service.Preview(owners.Capture(), new(loaded.Value.Binding, selection, Guid.NewGuid(), Guid.NewGuid()));
        Assert.IsNotNull(preview.Value, string.Join("; ", preview.Blockers));
        Assert.AreEqual(selection, preview.Value.Quote.Selection);
        Assert.AreEqual(expected.Cost, preview.Value.Quote.ChargedCost);
        Assert.AreEqual(expected.Essence, preview.Value.Quote.NewEssence);
        var confirmed = service.Confirm(owners.Capture(), new(preview.Value, true));
        Assert.IsNotNull(confirmed.Value, string.Join("; ", confirmed.Blockers));
        return (preview.Value, confirmed.Value);
    }

    private sealed record WareCase(CharacterAugmentationKind Kind, Guid SourceId, string Name, int Rating,
        Guid GradeId, string Grade, decimal Cost, decimal Essence, string SourceBook = "SR5",
        IReadOnlyList<CharacterAugmentationPurchaseEffect>? Effects = null);

    private static readonly WareCase Simrig = new(CharacterAugmentationKind.Cyberware,
        Guid.Parse("ed88f785-7d61-43ec-b4ed-0ebb94736f5e"), "Simrig", 0,
        Guid.Parse("23382221-fd16-44ec-8da7-9b935ed2c1ee"), "Standard", 4000m, 5.8m);

    private void AssertPrivateClosure(ReadyContext source, Owners owners,
        (CharacterCreationAugmentationPreview Preview, CharacterCreationAugmentationReceipt Receipt) purchase,
        bool finalized, WareCase expected,
        string legacySkillsRefusal = "current-skills-selected-cyberwares-unsupported")
    {
        var closure = Closure(source, owners);
        var saved = source.Store.Get(source.WorkspaceId).Value!;
        var history = History(saved.Document);
        Assert.IsNotNull(history.CharacterCreationAugmentationDraft);
        Assert.AreEqual(JsonSerializer.Serialize(purchase.Receipt),
            JsonSerializer.Serialize(history.CharacterCreationAugmentationReceipts!.Single()));
        // An active Create purchase lives in its confirmed installation draft;
        // Finalize materializes that installation into the native character.
        var character = XElement.Parse(finalized ? saved.Document.Content
            : history.CharacterCreationAugmentationDraft.Lines.Single().InstalledXml);
        var ware = character.Elements("cyberwares").Elements("cyberware").Single();
        Assert.AreEqual(expected.SourceId, Guid.Parse(ware.Element("sourceid")!.Value));
        Assert.AreEqual(expected.Kind.ToString(), ware.Element("improvementsource")!.Value);
        Assert.AreEqual(expected.Rating.ToString(System.Globalization.CultureInfo.InvariantCulture), ware.Element("rating")!.Value);
        Assert.AreEqual(expected.Grade, ware.Element("grade")!.Value);
        Assert.AreEqual(expected.Cost, purchase.Preview.Quote.ChargedCost);
        Assert.AreEqual(finalized, saved.Document.AuxiliaryState.CharacterCreationFinalizationArchive is not null);
        if (finalized)
        {
            AssertLegacySkillsRefusal(source, closure, legacySkillsRefusal);
        }
        AssertAugmentationEffects(character.Elements("improvements").Elements("improvement"),
            Guid.Parse(ware.Element("guid")!.Value), expected);
        using var target = new Target(source, retained: true);
        var service = new WorkspacePrivateRuleSourceClosureRestoreService(target.Store, target.Owners, source.Queries);
        using var review = service.Review(target.Owners.Capture(), closure.ExportPrivateBytes(), closure.Binding);
        AssertAvailable(review.Result, source, closure);
        string? projection = ReadCapturedOwnerProjection(source, closure, finalized, expected);
        Assert.AreEqual(finalized ? CurrentCharacterRuleSourceSemantics.ProfileV10 : CurrentCharacterRuleSourceSemantics.ProfileV7,
            closure.InspectCurrentEnvironment()!.ExecutionProfile);
        var result = service.Confirm(review, true);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, result.Outcome, Describe(result));
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(target.Directory, source.Queries);
        var reopened = cold.ExportPrivateRuleSourceClosure(target.Owners, target.Owners.Capture(),
            source.WorkspaceId, WorkspacePrivateRuleSourceClosureBinding.MaximumBytes);
        Assert.AreEqual(closure.Binding, reopened.Binding);
        Assert.IsTrue(closure.ExportPrivateBytes().AsSpan().SequenceEqual(reopened.ExportPrivateBytes()),
            "Cold canonical readmission must preserve every private history and current-source byte.");
        Assert.AreEqual(projection, ReadCapturedOwnerProjection(source, reopened, finalized, expected),
            "Cold restore must reproduce the canonical current owner projection.");
        Assert.AreEqual(JsonSerializer.Serialize(History(closure.ExportContinuation().Snapshot.Workspace.Document)),
            JsonSerializer.Serialize(History(reopened.ExportContinuation().Snapshot.Workspace.Document)));
        // Custody/current-source storage is read through its exact private export.
        // The store-only replay boundary must never be supplied by the carrier.
        using var record = JsonDocument.Parse(File.ReadAllText(target.RecordPath(source.WorkspaceId)));
        var localHistory = record.RootElement.GetProperty("LocalHistory").Deserialize<WorkspaceLocalHistory>()!;
        Assert.AreEqual(result.Receipt, localHistory.LastRestore);
        Assert.AreEqual(closure.Binding.ContentRevision, localHistory.ImportedThroughRevision);
        Assert.AreEqual(closure.Binding.ContinuationDigest, localHistory.ImportedSnapshotDigest);
        Assert.IsTrue(localHistory.IsImportedRevision(purchase.Receipt.ContentRevision));
        AssertPrivateReadSaveReopen(source, target, purchase, cold);
        if (expected.Effects?.Any(effect => effect.Type == "LifestyleCost") == true)
        {
            decimal discounted = ExerciseCurrentLifestyle10571(source, target, cold, reopened, hasWare: true);
            using var baseline = ReadyContext.Create(true, amendSettings: profile =>
            {
                if (!profile.Element("books")!.Elements("book").Any(book => book.Value == "CF"))
                    profile.Element("books")!.Add(new XElement("book", "CF"));
            });
            Finalize(baseline);
            var baselineClosure = Closure(baseline, new Owners());
            using var baselineTarget = new Target(baseline, retained: true);
            var restore = new WorkspacePrivateRuleSourceClosureRestoreService(
                baselineTarget.Store, baselineTarget.Owners, baseline.Queries);
            using var baselineReview = restore.Review(baselineTarget.Owners.Capture(),
                baselineClosure.ExportPrivateBytes(), baselineClosure.Binding);
            AssertAvailable(baselineReview.Result, baseline, baselineClosure);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, restore.Confirm(baselineReview, true).Outcome);
            var baselineCold = FileWorkspaceStore.CreateWithRetainedRuleSources(baselineTarget.Directory, baseline.Queries);
            decimal undiscounted = ExerciseCurrentLifestyle10571(
                baseline, baselineTarget, baselineCold, baselineClosure, hasWare: false);
            Assert.AreEqual(5m, undiscounted, "The matched ordinary Squatter baseline uses the same 1% share.");
            Assert.AreEqual(undiscounted * 0.90m, discounted, "Native per-occurrence LifestyleCost factor.");
            var afterLifestyle = cold.ExportPrivateRuleSourceClosure(target.Owners, target.Owners.Capture(),
                source.WorkspaceId, WorkspacePrivateRuleSourceClosureBinding.MaximumBytes);
            ReadCapturedOwnerProjection(source, afterLifestyle, true, expected);
        }
    }

    private static decimal ExerciseCurrentLifestyle10571(ReadyContext source, Target target,
        FileWorkspaceStore cold, WorkspacePrivateRuleSourceClosure before, bool hasWare)
    {
        Guid lifestyleId = Guid.NewGuid();
        var stamp = target.Owners.Capture();
        Assert.IsTrue(target.Owners.TryAcquire(stamp, out var lease));
        decimal cost;
        using (lease)
        {
            var maintenance = new CharacterCareerLifestyleMaintenanceService(cold, source.Resolver);
            var loaded = maintenance.LoadCurrent(target.Owners, stamp, lease, source.WorkspaceId);
            Assert.AreEqual(CharacterCareerLifestyleMaintenanceOutcome.Available, loaded.Outcome, loaded.Error);
            Assert.IsNotNull(loaded.State?.Authority);
            var ware = loaded.State.Authority.WareCosts;
            if (hasWare)
            {
                Assert.IsNotNull(ware);
                Assert.HasCount(1, ware.Occurrences);
                Assert.AreEqual("Bioware", ware.Occurrences[0].Kind);
                Assert.AreEqual(-10m, ware.Occurrences[0].Percentage);
            }
            else Assert.IsNull(ware);
            var option = loaded.State.Options.Single(row => row.Name == "Squatter");
            Assert.AreEqual(500m, option.BaseCost);
            // A real supported share keeps payment affordable with unmodified starting cash.
            var request = new CharacterCareerLifestyleMaintenanceRequest(source.WorkspaceId,
                Guid.NewGuid(), lifestyleId, CharacterCareerLifestyleMaintenanceKind.Create,
                option.OptionId, "Current source lifestyle", Percentage: 1m);
            var preview = maintenance.PreviewCurrent(target.Owners, stamp, lease, request);
            Assert.AreEqual(CharacterCareerLifestyleMaintenanceOutcome.Available, preview.Outcome, preview.Error);
            Assert.IsNotNull(preview.Preview);
            cost = preview.Preview.Quote.CostPerInterval;
            var committed = maintenance.CommitCurrent(target.Owners, stamp, lease,
                preview.Preview.Command with { ExplicitlyConfirmed = true, ExpectedPreviewDigest = preview.Preview.PreviewDigest });
            Assert.AreEqual(CharacterCareerLifestyleMaintenanceOutcome.Applied, committed.Outcome, committed.Error);
            AssertCurrentLifestylePayment10571(source, target, cold, lease, lifestyleId, cost);
            var display = ((IWorkspaceCurrentDisplayStoreCapability)cold)
                .GetCurrentDisplayWorkspace(target.Owners, stamp, lease, source.WorkspaceId);
            Assert.IsNotNull(display.Value, display.Error);
            Assert.AreEqual(display.Value.ContentRevision, display.Value.SavedRevision);
            var original = before.ExportContinuation().Snapshot.Workspace.Document;
            Assert.AreEqual(JsonSerializer.Serialize(original.AuxiliaryState.CharacterCreationFinalizationArchive),
                JsonSerializer.Serialize(display.Value.Document.AuxiliaryState.CharacterCreationFinalizationArchive));
            var oldRoot = XElement.Parse(original.Content);
            var newRoot = XElement.Parse(display.Value.Document.Content);
            foreach (string name in new[] { "cyberwares", "biowares", "improvements" })
                Assert.IsTrue(XNode.DeepEquals(oldRoot.Element(name), newRoot.Element(name)), name);
        }
        var saved = cold.ExportPrivateRuleSourceClosure(target.Owners, stamp, source.WorkspaceId,
            WorkspacePrivateRuleSourceClosureBinding.MaximumBytes);
        var reopened = FileWorkspaceStore.CreateWithRetainedRuleSources(target.Directory, source.Queries);
        var reexported = reopened.ExportPrivateRuleSourceClosure(target.Owners, stamp, source.WorkspaceId,
            WorkspacePrivateRuleSourceClosureBinding.MaximumBytes);
        Assert.AreEqual(saved.Binding, reexported.Binding);
        Assert.IsTrue(saved.ExportPrivateBytes().AsSpan().SequenceEqual(reexported.ExportPrivateBytes()),
            "Saved current sources and archived receipts survive a cold reopen byte for byte.");
        Assert.IsTrue(target.Owners.TryAcquire(stamp, out var reopenedLease));
        using (reopenedLease)
            AssertCurrentLifestylePayment10571(source, target, reopened, reopenedLease, lifestyleId, cost);
        return cost;
    }

    private static void AssertCurrentLifestylePayment10571(ReadyContext source, Target target,
        FileWorkspaceStore store, Chummer.Application.Owners.IOwnerContextLease lease, Guid lifestyleId, decimal cost)
    {
        var stamp = target.Owners.Capture();
        var loaded = new CharacterCareerLifestyleMaintenanceService(store, source.Resolver)
            .LoadCurrent(target.Owners, stamp, lease, source.WorkspaceId);
        Assert.AreEqual(CharacterCareerLifestyleMaintenanceOutcome.Available, loaded.Outcome, loaded.Error);
        Assert.IsNotNull(loaded.State);
        Assert.AreEqual(cost, loaded.State.Entries.Single(row => row.LifestyleId == lifestyleId).CostPerInterval);
        var payment = new CharacterCareerLifestylePaymentService(store, source.Resolver).PreviewCurrent(
            target.Owners, stamp, lease, new(source.WorkspaceId, Guid.NewGuid(), lifestyleId,
                new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Unspecified)));
        Assert.AreEqual(CharacterCareerLifestylePaymentOutcome.Available, payment.Outcome, payment.Error);
        Assert.IsNotNull(payment.Preview);
        Assert.AreEqual(cost, payment.Preview.Quote.Inputs.TotalIncrementCost);
        Assert.AreEqual(-cost, payment.Preview.Quote.Increment.NuyenDelta);
    }

    private static string? ReadCapturedOwnerProjection(ReadyContext source, WorkspacePrivateRuleSourceClosure closure,
        bool finalized, WareCase expected)
    {
        var decoded = WorkspacePrivateRuleSourceClosure.DecodeForRestore(
            closure.ExportPrivateBytes(), closure.Binding, source.Queries, default);
        var environment = decoded.CurrentEnvironment!;
        var capture = decoded.Captures[environment.CaptureDigest];
        var inputs = RetainedCharacterRuleSourceInputs.Import(capture.ExportPrivateInputs(), capture.IntegrityDigest);
        // A live complete-sourcebook export captures essence dependencies even
        // before finalization. This observation recipe does not upgrade the
        // consumer's execution profile or any previously sealed legacy capture.
        Assert.IsTrue(RetainedCharacterRuleSourceInputs.HasSourcebookRecipe11202(inputs.DependencyRecipe1244));
        Assert.AreEqual(RetainedCharacterRuleSourceInputs.EssenceDependencyRecipe1244, inputs.BaseDependencyRecipe2330);
        if (!finalized) return null;

        // The ordinary producer has no explicit V4 Creation execution request.
        // Its current capture must nevertheless contain the exact source inputs
        // used by the finalized owner lookup, including grades and both catalogs.
        foreach (string file in new[] { "cyberware.xml", "bioware.xml" })
        {
            string path = Path.Combine(inputs.Catalog.BaseDataPath, file);
            Assert.IsTrue(inputs.FileExists(path), "Installed ware requires captured file-existence evidence.");
            Assert.IsTrue(inputs.ReadAllBytes(path).AsSpan().SequenceEqual(
                File.ReadAllBytes(Path.Combine(CoreRoot(), "Chummer", "data", file))),
                "The retained ware catalog must be the exact producer bytes.");
        }
        var resolution = capture.CreateCurrentEnvironmentResolution(environment.ExecutionProfile!, environment.ExecutionProfileFingerprint!);
        Assert.IsNotNull(resolution);
        var context = resolution.Resolver.TryCreateContext(decoded.Snapshot.Workspace.Document.Content)
            as ICharacterSheetOwnerSourceContext;
        Assert.IsNotNull(context);
        if (expected.Effects?.Any(effect => effect.Type == "LifestyleCost") == true)
        {
            var costCharacter = XElement.Parse(decoded.Snapshot.Workspace.Document.Content);
            var sourceContext = (ICharacterSourceDataContext)context;
            Assert.IsTrue(CharacterCreationLifestyleImprovementRules.TryResolveSourceBackedWareCosts(
                costCharacter, sourceContext, out var costs, out var consumed));
            Assert.IsNotNull(costs);
            Assert.HasCount(1, consumed);
            Assert.AreEqual(-10m, costs.Occurrences.Single().Percentage);
            foreach (var field in new[] { "sourcename", "improvementsource", "val", "enabled", "condition" })
            {
                var forged = new XElement(costCharacter);
                forged.Element("improvements")!.Elements("improvement").Single().SetElementValue(field, field switch
                {
                    "sourcename" => Guid.NewGuid().ToString("D"),
                    "improvementsource" => "Quality",
                    "val" => "-20",
                    "enabled" => "0",
                    _ => "once"
                });
                Assert.IsFalse(CharacterCreationLifestyleImprovementRules.TryResolveSourceBackedWareCosts(
                    forged, sourceContext, out _, out _), field);
            }
            var foreignSource = new XElement(costCharacter);
            foreignSource.Element("cyberwares")!.Element("cyberware")!.SetElementValue("sourceid", Guid.NewGuid());
            Assert.IsFalse(CharacterCreationLifestyleImprovementRules.TryResolveSourceBackedWareCosts(
                foreignSource, sourceContext, out _, out _), "foreign source owner");
        }
        else if (finalized)
        {
            Assert.IsTrue(CharacterCreationLifestyleImprovementRules.TryResolveSourceBackedWareCosts(
                XElement.Parse(decoded.Snapshot.Workspace.Document.Content), (ICharacterSourceDataContext)context,
                out var costs, out var consumed));
            Assert.IsNull(costs, "Unrelated ware effects must not create lifestyle costs.");
            Assert.HasCount(0, consumed);
        }
        Assert.IsTrue(context.TryResolveSheetOwnerSource(expected.Kind.ToString(), expected.SourceId, out var owner));
        Assert.IsNotNull(owner);
        Assert.AreEqual(expected.Kind.ToString(), owner.Kind);
        Assert.AreEqual(expected.SourceId, owner.SourceId);
        Assert.AreEqual(expected.Name, owner.Name);
        Assert.AreEqual(expected.SourceBook, owner.SourceBook);
        Assert.AreEqual("0", XElement.Parse(owner.SourceXml).Element("capacity")!.Value);
        Assert.IsTrue(context.TryResolveSheetWareGrade(expected.Kind.ToString(), expected.Grade, out var grade));
        Assert.IsNotNull(grade);
        Assert.AreEqual(expected.Kind + "Grade", grade.Kind);
        Assert.AreEqual(expected.GradeId, grade.SourceId);
        Assert.AreEqual(expected.Grade, grade.Name);
        using var recovery = new WorkspacePrivateRuleSourceClosure.ObservationRecovery(
            decoded, source.Queries);
        var workspace = decoded.Snapshot.Workspace;
        var stored = new WorkspaceStoredDocument(workspace.Id, workspace.Document,
            workspace.ContentRevision, workspace.SavedRevision, workspace.LastUpdatedUtc)
            .WithValidatedCreationReceiptHistory(recovery);
        var current = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(stored, capture, source.Queries);
        Assert.IsNotNull(current);
        var projection = CharacterSheetDerivedQuery.ParseImportedCareer5688(current);
        Assert.IsTrue(projection.IsCurrent, "The actual native owner/history compiler must admit the current projection.");
        Assert.AreEqual(expected.Essence, projection.Sheet.Essence, "Essence must be calculated from the actual source, rating and grade.");
        var character = XElement.Parse(decoded.Snapshot.Workspace.Document.Content);
        Guid instanceId = Guid.Parse(character.Elements("cyberwares").Elements("cyberware").Single().Element("guid")!.Value);
        AssertAugmentationEffects(projection.Owners!.Effects, instanceId, expected);
        foreach (var effect in expected.Effects ?? [])
        {
            if (effect.Type is "DamageResistance" or "LifestyleCost")
                Assert.AreEqual(effect.Value, (decimal)projection.Sheet.OtherPoolsAndModifiers![
                    effect.Type == "DamageResistance" ? "DamageResistanceModifier" : "LifestyleCost"]);
            if (effect.Type is "UnarmedDV" or "UnarmedDVPhysical")
            {
                var kind = effect.Type == "UnarmedDV" ? CharacterSheetRuleModifierKind.UnarmedDamageBonus
                    : CharacterSheetRuleModifierKind.UnarmedDamagePhysical;
                var modifier = projection.Sheet.RuleModifiers!.Single(row => row.Kind == kind);
                Assert.AreEqual(instanceId, modifier.OwnerId);
                Assert.AreEqual(effect.Value, modifier.Value);
                Assert.AreEqual(effect.ImprovedName, modifier.Target);
                Assert.AreEqual(effect.Condition, modifier.Condition);
            }
        }
        return projection.Sheet.AuthorityDigest;
    }

    private static void AssertAugmentationEffects(IEnumerable<XElement> effects, Guid instanceId, WareCase expected)
    {
        var rows = effects.ToArray();
        var planned = expected.Effects ?? [];
        Assert.AreEqual(planned.Count, rows.Length, "The saved and recompiled graph must retain every purchase effect.");
        foreach (var effect in planned)
        {
            var row = rows.Single(item => item.Element("improvementttype")!.Value == effect.Type);
            Assert.AreEqual(instanceId.ToString("D"), row.Element("sourcename")!.Value);
            Assert.AreEqual(expected.Kind.ToString(), row.Element("improvementsource")!.Value);
            foreach (var (field, value) in new (string, string)[] {
                ("improvedname", effect.ImprovedName), ("target", effect.Target), ("unique", effect.UniqueName),
                ("condition", effect.Condition), ("exclude", effect.Exclude) })
                Assert.AreEqual(value, row.Element(field)!.Value, effect.Type + "/" + field);
            foreach (var (field, value) in new (string, decimal)[] {
                ("val", effect.Value), ("min", effect.Minimum), ("max", effect.Maximum), ("aug", effect.Augmented),
                ("augmax", effect.AugmentedMaximum), ("rating", effect.Rating), ("addtorating", effect.AddToRating), ("enabled", 1m) })
                Assert.AreEqual(value, decimal.Parse(row.Element(field)!.Value, System.Globalization.CultureInfo.InvariantCulture),
                    effect.Type + "/" + field);
            Assert.IsTrue(string.Equals("False", row.Element("custom")!.Value, StringComparison.OrdinalIgnoreCase));
        }
    }

    [TestMethod]
    public void Finalized_augmentation_current_admission_refuses_unresolved_owners()
    {
        using var source = ReadyContext.Create(true);
        Purchase(source, new Owners());
        Finalize(source);
        var closure = Closure(source, new Owners());
        AssertMalformedOwners(source, closure, "missing-source", "duplicate-source-id", "foreign-source-book",
            "foreign-kind", "malformed-grade", "saved-bonus", "unsupported-skillware",
            "missing-capacity", "nonzero-capacity", "parented-capacity", "nested-capacity-owner", "saved-limbslot");
    }

    private static void AssertMalformedOwners(ReadyContext source, WorkspacePrivateRuleSourceClosure closure,
        params string[] scenarios)
    {
        var decoded = WorkspacePrivateRuleSourceClosure.DecodeForRestore(
            closure.ExportPrivateBytes(), closure.Binding, source.Queries, default);
        var capture = decoded.Captures[decoded.CurrentEnvironment!.CaptureDigest];
        var saved = source.Store.Get(source.WorkspaceId).Value!;
        string before = JsonSerializer.Serialize(saved);
        string recordPath = Path.Combine(source.Directory, "workspaces", source.WorkspaceId.Value + ".json");
        byte[] recordBefore = File.ReadAllBytes(recordPath);
        byte[] sourcesBefore = capture.ExportPrivateInputs();
        using var recovery = new WorkspacePrivateRuleSourceClosure.ObservationRecovery(
            decoded, source.Queries);
        var valid = CharacterCurrentRuleEnvironmentAdmission.AdmitCurrentEnvironment(
            saved.WithValidatedCreationReceiptHistory(recovery), capture, source.Queries);
        Assert.IsNotNull(valid.Execution, "The unchanged owner must be admitted before testing malformed owners."
            + CanonicalFailure(source, closure));
        // Use the same XML serialization and retained profile/source setup as the
        // mutations. An unrelated recapture failure must fail this positive control.
        string unchangedXml = XElement.Parse(saved.Document.Content).ToString(SaveOptions.DisableFormatting);
        var unchangedCapture = capture.RecaptureCurrentEnvironment(unchangedXml,
            CurrentCharacterRuleSourceSemantics.ProfileV10, CurrentCharacterRuleSourceSemantics.FingerprintV10);
        Assert.IsNotNull(unchangedCapture, "The unchanged owner must recapture before testing malformed owners.");
        Assert.IsTrue(unchangedCapture.MatchesOriginalCharacter(unchangedXml));
        foreach (string scenario in scenarios)
        {
            var root = XElement.Parse(saved.Document.Content);
            var ware = root.Elements("cyberwares").Elements("cyberware").Single();
            switch (scenario)
            {
                case "missing-effect":
                    root.Element("improvements")!.Elements("improvement").First().Remove(); break;
                case "duplicate-effect":
                    root.Element("improvements")!.Add(new XElement(root.Element("improvements")!.Elements("improvement").First())); break;
                case "forged-effect-value":
                    root.Element("improvements")!.Elements("improvement").First().SetElementValue("val", "999"); break;
                case "foreign-effect-owner":
                    root.Element("improvements")!.Elements("improvement").First()
                        .SetElementValue("sourcename", "00000000-0000-0000-0000-000000000001"); break;
                case "foreign-effect-source":
                    root.Element("improvements")!.Elements("improvement").First().SetElementValue("improvementsource", "Cyberware"); break;
                case "forged-effect-target":
                    root.Element("improvements")!.Elements("improvement").First().SetElementValue("improvedname", "AGI"); break;
                case "forged-effect-condition":
                    root.Element("improvements")!.Elements("improvement").First().SetElementValue("condition", "create"); break;
                case "disabled-effect":
                    root.Element("improvements")!.Elements("improvement").First().SetElementValue("enabled", "0"); break;
                case "unknown-effect-type":
                    root.Element("improvements")!.Elements("improvement").First().SetElementValue("improvementttype", "UnknownEffect10561"); break;
                case "effect-attribute":
                    root.Element("improvements")!.Elements("improvement").First().SetAttributeValue("unknown", "1"); break;
                case "saved-effect-attribute":
                    ware.Element("bonus")!.Elements().First().SetAttributeValue("unknown", "1"); break;
                case "flag-value":
                    ware.Element("bonus")!.Element("unarmeddvphysical")!.Value = "1"; break;
                case "flag-child":
                    ware.Element("bonus")!.Element("unarmeddvphysical")!.Add(new XElement("val", "1")); break;
                case "flag-attribute":
                    ware.Element("bonus")!.Element("unarmeddvphysical")!.SetAttributeValue("precedence", "0"); break;
                case "scalar-child":
                    ware.Element("bonus")!.Element("unarmeddv")!.Add(new XElement("val", "1")); break;
                case "below-source-minimum-rating":
                    ware.SetElementValue("rating", "0"); break;
                case "missing-source":
                    ware.SetElementValue("sourceid", "00000000-0000-0000-0000-000000000001"); break;
                case "duplicate-source-id":
                    ware.Add(new XElement(ware.Element("sourceid")!)); break;
                case "foreign-source-book":
                    ware.SetElementValue("source", "CF"); break;
                case "foreign-kind":
                    ware.SetElementValue("improvementsource", "Bioware"); break;
                case "malformed-grade":
                    ware.Element("grade")!.ReplaceWith(new XElement("grade", new XElement("name", "Standard"))); break;
                case "saved-bonus":
                    ware.Element("bonus")!.Add(new XElement("skill", new XElement("name", "Pistols"), new XElement("val", "1"))); break;
                case "missing-capacity":
                    ware.Element("capacity")!.Remove(); break;
                case "nonzero-capacity":
                    ware.SetElementValue("capacity", "1"); break;
                case "parented-capacity":
                    ware.SetElementValue("parentid", "00000000-0000-0000-0000-000000000001"); break;
                case "saved-limbslot":
                    ware.SetElementValue("limbslot", "arm"); break;
                case "nested-capacity-owner":
                    var child = new XElement(ware);
                    child.SetElementValue("guid", "00000000-0000-0000-0000-000000000002");
                    ware.Add(new XElement("children", child)); break;
                case "unsupported-skillware":
                    // A real retained Skilljack source owns skillsoft access.
                    // Empty saved improvements cannot make that mechanic inert.
                    ware.SetElementValue("sourceid", "d31497dd-2be9-4b8a-808f-3ced36287c0c");
                    ware.SetElementValue("name", "Skilljack");
                    ware.SetElementValue("rating", "1");
                    ware.SetElementValue("ess", "Rating * 0.1");
                    ware.SetElementValue("avail", "Rating * 2");
                    ware.SetElementValue("cost", "Rating * 20000");
                    ware.Element("bonus")!.Add(new XElement("skillsoftaccess", new XAttribute("precedence", "0"), "Rating"));
                    break;
            }
            string xml = root.ToString(SaveOptions.DisableFormatting);
            Assert.AreNotEqual(unchangedXml, xml, scenario);
            // Recapture only the same retained sources for these changed current
            // owners. This is observation, never a source or purchase permission.
            var changedCapture = capture.RecaptureCurrentEnvironment(xml,
                CurrentCharacterRuleSourceSemantics.ProfileV10, CurrentCharacterRuleSourceSemantics.FingerprintV10);
            var candidate = (saved with
            {
                Document = saved.Document with { State = saved.Document.State with { Payload = xml } }
            })
                .WithValidatedCreationReceiptHistory(recovery);
            if (changedCapture is null)
            {
                // Recapture may refuse before final admission (including a missing
                // lifestyle effect). The original capture cannot authorize new XML.
                var rejected = CharacterCurrentRuleEnvironmentAdmission.AdmitCurrentEnvironment(candidate, capture, source.Queries);
                Assert.IsNull(rejected.Execution, scenario);
                CollectionAssert.AreEqual(new[] { "current-rule-environment-character-mismatch" }, rejected.Blockers.ToArray(), scenario);
            }
            else
            {
                var current = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(candidate, changedCapture, source.Queries);
                Assert.IsNotNull(current, scenario);
                Assert.AreEqual(CurrentCharacterRuleSourceSemantics.ProfileV10, current.SemanticsProfile, scenario);
                Assert.AreEqual(CurrentCharacterRuleSourceSemantics.FingerprintV10, current.SemanticsFingerprint, scenario);
                var rejected = CharacterCurrentRuleEnvironmentAdmission.AdmitCurrentEnvironment(candidate, changedCapture, source.Queries);
                Assert.IsNull(rejected.Execution, scenario);
                Assert.IsNotEmpty(rejected.Blockers, scenario);
            }
            Assert.AreEqual(before, JsonSerializer.Serialize(source.Store.Get(source.WorkspaceId).Value), scenario);
            Assert.IsTrue(recordBefore.AsSpan().SequenceEqual(File.ReadAllBytes(recordPath)), scenario);
        }
        Assert.AreEqual(before, JsonSerializer.Serialize(source.Store.Get(source.WorkspaceId).Value));
        Assert.IsTrue(sourcesBefore.AsSpan().SequenceEqual(capture.ExportPrivateInputs()),
            "Malformed-owner observations must preserve the original retained source bytes.");
    }

    [TestMethod]
    public void Private_closure_refuses_foreign_origin_without_independent_admission()
    {
        using var source = ReadyContext.Create(true);
        var owners = new Owners();
        Purchase(source, owners);
        var closure = Closure(source, owners);
        var decoded = WorkspacePrivateRuleSourceClosure.DecodeForRestore(closure.ExportPrivateBytes(), closure.Binding, source.Queries, default);
        var saved = decoded.Snapshot.Workspace;
        var document = saved.Document;
        var state = new WorkspaceHistoricalState(document.Format.ToString(), JsonSerializer.Serialize(document.PayloadEnvelope),
            JsonSerializer.Serialize(document.AuxiliaryState), CharacterCareerMartialAcquisitionTransaction.SourceDigest(document),
            WorkspaceDocumentAuxiliaryStateDigest.Compute(document.AuxiliaryState), CharacterCareerMartialAcquisitionTransaction.Hash(document.Content));
        var trust = source.Store.WorkspaceOriginTrust;
        var observation = new WorkspaceHistoricalObservation(1, trust.OriginId, owners.Current.NormalizedValue, true,
            saved.Id.Value, Guid.NewGuid().ToString("N"), "", saved.ContentRevision, saved.ContentRevision,
            saved.SavedRevision, saved.SavedRevision, state, state,
            decoded.CurrentEnvironment!.CaptureDigest, decoded.CurrentEnvironment.CaptureDigest, null);
        var foreign = WorkspacePrivateRuleSourceClosure.Create(decoded.Snapshot,
            decoded.Captures.Values.Select(c => c.ExportPrivateInputs()).ToArray(), decoded.Campaigns,
            WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, default, decoded.CurrentEnvironment, new([trust.Sign(observation)]));
        using var target = new Target(source, retained: true);
        var service = new WorkspacePrivateRuleSourceClosureRestoreService(target.Store, target.Owners, source.Queries);
        using var review = service.Review(target.Owners.Capture(), foreign.ExportPrivateBytes(), foreign.Binding);
        AssertAvailable(review.Result, source, foreign);
        var result = service.Confirm(review, true);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Conflict, result.Outcome, Describe(result));
        Assert.IsFalse(File.Exists(target.RecordPath(source.WorkspaceId)));
    }

    private static (CharacterCreationAugmentationPreview Preview, CharacterCreationAugmentationReceipt Receipt) Purchase(
        ReadyContext source, Owners owners)
    {
        var service = Augmentations(source, source.Store, owners);
        var loaded = service.Load(owners.Capture(), source.WorkspaceId, CharacterAugmentationKind.Cyberware);
        Assert.IsNotNull(loaded.Value, string.Join("; ", loaded.Blockers));
        var preview = CharacterCreationAugmentationTests.LegalPreview(service, owners.Capture(), loaded.Value);
        var result = service.Confirm(owners.Capture(), new(preview, true));
        Assert.IsNotNull(result.Value, string.Join("; ", result.Blockers));
        return (preview, result.Value);
    }

    private static CharacterCreationAugmentationService Augmentations(ReadyContext source, FileWorkspaceStore store, Owners owners)
        => new(store, owners, source.Resolver, new FileSystemCharacterCyberwarePurchaseAuthority(
            new FileSystemContentOverlayCatalogService(CoreRoot(), CoreRoot(), null), source.Resolver));

    private static void Finalize(ReadyContext source)
    {
        var loaded = source.Finalizer.Load(new(source.WorkspaceId));
        Assert.IsNotNull(loaded.Value, string.Join("; ", loaded.Blockers));
        var cash = loaded.Value.StartingCashSource!;
        var review = source.Finalizer.Review(new(loaded.Value.Binding) { StartingCash = new(cash.AuthorityDigest, cash.Dice) });
        Assert.IsNotNull(review.Value, string.Join("; ", review.Blockers));
        Assert.IsTrue(review.Value.CanConfirm, string.Join("; ", review.Value.Blockers));
        var result = source.Finalizer.Confirm(new(loaded.Value.Binding, review.Value.PreviewDigest, review.Value.Plan!.PlanDigest,
            "augmentation-continuation-finalize", true) { StartingCash = review.Value.Plan.StartingCash });
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, result.Outcome, string.Join("; ", result.Blockers));
    }

    private static WorkspaceContinuationExport Export(FileWorkspaceStore store, Owners owners, CharacterWorkspaceId id)
    {
        var result = new WorkspaceContinuationExportService(store, owners).Export(owners.Capture(), id);
        Assert.IsNotNull(result.Value, result.Error);
        return result.Value;
    }

    private static WorkspacePrivateRuleSourceClosure Closure(ReadyContext source, Owners owners)
        => FileWorkspaceStore.CreateWithRetainedRuleSources(source.Directory, source.Queries)
            .ExportCurrentRuleEnvironmentClosure(owners, owners.Capture(), source.WorkspaceId,
                WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, source.Resolver);

    private static WorkspaceContinuationRestoreService Service(ReadyContext source, Target target, ICharacterSourceDataResolver? resolver = null)
        => new(target.Store, target.Owners, resolver ?? source.Resolver, source.Queries,
            new XmlLifeModulesCatalogService(Path.Combine(CoreRoot(), "Chummer", "data", "lifemodules.xml")), MaximumBytes);

    private WorkspaceContinuationRestoreResult Restore(ReadyContext source, Target target, WorkspaceContinuationExport exported)
    {
        var service = Service(source, target);
        using var review = service.Review(target.Owners.Capture(), Encode(exported));
        AssertAvailable(review.Result);
        var result = service.Confirm(review, true);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, result.Outcome, Describe(result));
        return result;
    }

    private static void AssertRestored(Target target, WorkspaceContinuationExport exported, WorkspaceContinuationRestoreReceipt receipt)
    {
        var cold = new FileWorkspaceStore(target.Directory);
        var reopened = Export(cold, target.Owners, exported.Snapshot.Workspace.Id);
        Assert.AreEqual(JsonSerializer.Serialize(exported), JsonSerializer.Serialize(reopened));
        var stored = target.Read(exported.Snapshot.Workspace.Id);
        Assert.AreEqual(receipt, stored.LocalHistory!.LastRestore);
        Assert.AreEqual(exported.SnapshotDigest, stored.LocalHistory.ImportedSnapshotDigest);
        Assert.AreEqual(stored.ContentRevision, stored.LocalHistory.ImportedThroughRevision);
        Assert.AreEqual(0, target.Owners.ActiveLeases);
    }

    private static void AssertPrivateReadSaveReopen(ReadyContext source, Target target,
        (CharacterCreationAugmentationPreview Preview, CharacterCreationAugmentationReceipt Receipt) purchase,
        FileWorkspaceStore store)
    {
        string before = File.ReadAllText(target.RecordPath(source.WorkspaceId));
        var owner = target.Owners.Capture();
        var codecs = new RulesetWorkspaceCodecResolver([new Sr5WorkspaceCodec(source.Queries,
            new XmlCharacterSectionQueries(new CharacterSectionService(source.Resolver)),
            new XmlCharacterMetadataCommands(new CharacterFileService()))]);
        WorkspaceService Api(FileWorkspaceStore currentStore) => new(currentStore, codecs, new WorkspaceImportRulesetDetector());
        WorkspaceOverviewProjection Display(FileWorkspaceStore currentStore)
        {
            var api = Api(currentStore);
            Assert.IsTrue(target.Owners.TryAcquire(owner, out var lease));
            using (lease)
            {
                var read = api.GetCurrentDisplayWorkspace(target.Owners, owner, lease!, source.WorkspaceId);
                Assert.IsTrue(read.Success, read.Error);
                Assert.IsNotNull(read.Value);
                var overview = api.GetCurrentDisplayOverview(target.Owners, owner, lease!, source.WorkspaceId);
                Assert.IsTrue(overview.Success, overview.Error);
                Assert.IsNotNull(overview.Value);
                Assert.IsTrue(overview.Value.Validation.IsValid);
                Assert.AreEqual(JsonSerializer.Serialize(read.Value), JsonSerializer.Serialize(overview.Value.Workspace));
                return overview.Value;
            }
        }

        // Raw Get is intentionally unsupported; actual display uses the original owner's live lease.
        var raw = store.Get(source.WorkspaceId);
        Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, raw.Outcome);
        Assert.IsNull(raw.Value);
        var displayed = Display(store);
        var current = store.WithCurrentRuleEnvironment(target.Owners, owner, source.WorkspaceId, (saved, _) => saved);
        Assert.AreEqual(source.WorkspaceId, displayed.Workspace.Id);
        Assert.AreEqual(JsonSerializer.Serialize(current.Document), JsonSerializer.Serialize(displayed.Workspace.Document));
        Assert.AreEqual(current.ContentRevision, displayed.Workspace.ContentRevision);
        Assert.AreEqual(current.SavedRevision, displayed.Workspace.SavedRevision);
        Assert.IsFalse(current.CanReplayReceipt(purchase.Receipt.ContentRevision));
        Assert.AreEqual(current.ContentRevision, current.SavedRevision, "Restored checkpoint must already be saved.");
        Assert.IsTrue(target.Owners.TryAcquire(owner, out var saveLease));
        using (saveLease)
        {
            // This reaches the real store SaveCurrent and its retained-source receipt codec.
            var saved = Api(store).SaveCurrent(target.Owners, owner, saveLease!, source.WorkspaceId, current.ContentRevision);
            Assert.IsTrue(saved.Success, saved.Error);
            Assert.IsNotNull(saved.Value);
            Assert.AreEqual(source.WorkspaceId, saved.Value.Id);
            Assert.AreEqual(current.ContentRevision, saved.Value.ContentRevision);
            Assert.AreEqual(current.ContentRevision, saved.Value.SavedRevision);
        }

        // A new retained store performs fresh admission; a private export is not a display reopen.
        var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(target.Directory, source.Queries);
        Assert.AreEqual(JsonSerializer.Serialize(displayed.Workspace), JsonSerializer.Serialize(Display(cold).Workspace));
        var reopened = cold.WithCurrentRuleEnvironment(target.Owners, owner, source.WorkspaceId, (saved, _) => saved);
        Assert.AreEqual(JsonSerializer.Serialize(current.Document), JsonSerializer.Serialize(reopened.Document));
        Assert.AreEqual(JsonSerializer.Serialize(current.LocalHistory), JsonSerializer.Serialize(reopened.LocalHistory));
        Assert.IsFalse(reopened.CanReplayReceipt(purchase.Receipt.ContentRevision));
        Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, cold.Get(source.WorkspaceId).Outcome);
        var service = Augmentations(source, cold, target.Owners);
        var recovered = service.Recover(owner, source.WorkspaceId, purchase.Receipt.OperationId);
        Assert.IsNull(recovered.Value);
        CollectionAssert.AreEqual(new[] { "The saved runner is unavailable." }, recovered.Blockers.ToArray(),
            "Private Recover refuses raw reads before the imported-history semantic lookup.");
        Assert.IsNull(service.Confirm(owner, new(purchase.Preview, true)).Value);
        Assert.AreEqual(before, File.ReadAllText(target.RecordPath(source.WorkspaceId)),
            "Display, idempotent Save, cold reopen and refused replay must leave the saved record unchanged.");
        Assert.IsFalse(File.Exists(target.RecordPath(source.WorkspaceId) + ".creation-augmentation-pending"));
        Assert.AreEqual(0, target.Owners.ActiveLeases);
    }

    private static void AssertImportedReplayRejected(ReadyContext source, Target target,
        (CharacterCreationAugmentationPreview Preview, CharacterCreationAugmentationReceipt Receipt) purchase,
        FileWorkspaceStore? retainedStore = null)
    {
        var replayStore = retainedStore ?? new FileWorkspaceStore(target.Directory);
        var service = Augmentations(source, replayStore, target.Owners);
        var read = replayStore.Get(source.WorkspaceId);
        Assert.IsNotNull(read.Value, read.Error);
        var current = read.Value;
        Assert.IsFalse(current.CanReplayReceipt(purchase.Receipt.ContentRevision));
        string before = File.ReadAllText(target.RecordPath(source.WorkspaceId));
        var recovered = service.Recover(target.Owners.Capture(), source.WorkspaceId, purchase.Receipt.OperationId);
        Assert.IsNull(recovered.Value);
        StringAssert.Contains(string.Join("; ", recovered.Blockers), "imported history");
        Assert.IsNull(service.Confirm(target.Owners.Capture(), new(purchase.Preview, true)).Value);
        Assert.AreEqual(before, File.ReadAllText(target.RecordPath(source.WorkspaceId)));
        Assert.IsFalse(File.Exists(target.RecordPath(source.WorkspaceId) + ".creation-augmentation-pending"));
    }

    private static WorkspaceDocumentAuxiliaryState History(WorkspaceDocument document)
        => document.AuxiliaryState.CharacterCreationFinalizationArchive?.State ?? document.AuxiliaryState;
    private static byte[] Encode(WorkspaceContinuationExport exported) => WorkspaceContinuationCodec.Encode(exported, MaximumBytes);
    private static string Describe(WorkspaceContinuationRestoreResult result) => JsonSerializer.Serialize(result);
    private void AssertAvailable(WorkspaceContinuationRestoreResult result, ReadyContext? source = null,
        WorkspacePrivateRuleSourceClosure? closure = null)
    {
        string[] stages = _admissionStages.ToArray();
        int start = Array.LastIndexOf(stages, "admission-evaluate");
        string trace = string.Join(" -> ", stages.Skip(Math.Max(0, start)));
        string codes = string.Join(", ", _admissionBlockers.Distinct());
        string diagnostic = result.Outcome != WorkspaceContinuationRestoreOutcome.Available && source is not null && closure is not null
            ? CanonicalFailure(source, closure) : "";
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, result.Outcome,
            Describe(result) + "; fixed admission stage names: " + trace + "; fixed blockers: " + codes + diagnostic);
    }

    private static string CanonicalFailure(ReadyContext source, WorkspacePrivateRuleSourceClosure closure)
    {
        var decoded = WorkspacePrivateRuleSourceClosure.DecodeForRestore(closure.ExportPrivateBytes(), closure.Binding, source.Queries, default);
        var capture = decoded.Captures[decoded.CurrentEnvironment!.CaptureDigest];
        var workspace = decoded.Snapshot.Workspace;
        var stored = new WorkspaceStoredDocument(workspace.Id, workspace.Document,
            workspace.ContentRevision, workspace.SavedRevision, workspace.LastUpdatedUtc);
        // Match incoming Review -> TryAdmitCore3287, including its real archive
        // recovery. A store-only CurrentReadEvaluation is not part of that route.
        // An unproven snapshot can fail native history before reaching the
        // selected-owner/source blocker and cannot diagnose this route.
        using var recovery = new WorkspacePrivateRuleSourceClosure.ObservationRecovery(
            decoded, source.Queries);
        stored = stored.WithValidatedCreationReceiptHistory(recovery);
        var current = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(stored, capture, source.Queries);
        if (current is null) return "; diagnostic: context-unavailable";
        var resolution = capture.CreateCurrentEnvironmentResolution(current.SemanticsProfile, current.SemanticsFingerprint);
        if (resolution is null) return "; diagnostic: resolution-unavailable";
        // Match admission's private evaluation lifetime; no synthetic source or
        // caller-facing authority is introduced by this test diagnostic.
        using var evaluation = (resolution as IRetainedCurrentRuleEvaluationIssuer2764)?.BeginRetainedEvaluation2764(current);
        foreach (var domain in Enum.GetValues<CharacterCurrentRuleDomain>())
        {
            if (domain == CharacterCurrentRuleDomain.Skills
                && UnprunedSkillsFailure(current, resolution) is { } skillsFailure)
                return "; diagnostic: catalog-Skills: " + skillsFailure;
            var catalog = resolution.ValidateCurrentRuleCatalog(current, domain);
            if (catalog is null) return $"; diagnostic: catalog-{domain}-unavailable";
            if (!catalog.IsComplete) return $"; diagnostic: catalog-{domain}: "
                + string.Join(", ", catalog.Input.Blockers.Concat(catalog.Blockers).Select(FixedAdmissionCode).Distinct());
            var execution = resolution.ExecuteCurrentRuleDomain(current, catalog);
            if (execution is null && domain == CharacterCurrentRuleDomain.Profile)
                return "; diagnostic: execute-Profile: " + UnprunedProfileFailure(current, resolution, catalog);
            if (execution is null || !execution.IsComplete) return $"; diagnostic: execute-{domain}: "
                + string.Join(", ", execution?.Blockers.Select(FixedAdmissionCode) ?? ["unavailable"]);
        }
        return "; diagnostic: domains-complete-final-fence-unresolved";
    }

    private static string UnprunedProfileFailure(CharacterCurrentRuleEnvironmentContext current,
        CharacterCreationRuleSourceResolution resolution, CharacterCurrentRuleCatalogValidation catalog)
    {
        // The public wrapper drops an incomplete execution. Reenter only its
        // existing Profile hook, with the real validated catalog and retained
        // evaluation, to read the fixed blockers before that pruning boundary.
        // The hook still opens and validates the exact production source scope.
        if (catalog.Domain != CharacterCurrentRuleDomain.Profile
            || !resolution.HasValidatedCurrentRuleCatalog(current, catalog))
            return "current-profile-probe-catalog-unavailable";
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var execute = resolution.GetType().GetMethod("ExecuteCurrentCreation", flags);
        if (execute is null) return "current-profile-probe-hook-unavailable";
        var parserFaults = new List<string>();
        try
        {
            object?[] arguments = [current, catalog, CancellationToken.None, null];
            // 10530 reaches this hook, but the inner sheet parser replaces
            // non-sheet exceptions with UnsupportedGraph before returning.
            // Observe only this invocation, including that swallowed fault.
            CaptureSheetParserFaults(() => execute.Invoke(resolution, arguments), parserFaults);
            if (parserFaults.Count == 0) parserFaults.Add("current-sheet-parser-fault-not-observed");
            else if (parserFaults.Count == 16) parserFaults.Add("current-sheet-parser-fault-limit-reached");
            if (arguments[3] is not CharacterCurrentRuleDomainExecution execution)
                return "current-profile-probe-execution-unavailable";
            if (execution.IsComplete) return "current-profile-probe-complete-after-wrapper-refusal";
            var codes = execution.Blockers.Select(FixedAdmissionCode).Concat(parserFaults).Distinct().ToArray();
            return codes.Length == 0 ? "current-profile-probe-incomplete-without-code" : string.Join(", ", codes);
        }
        catch (TargetInvocationException error)
        {
            return "current-profile-probe-exception: " + string.Join(", ",
                new[] { FixedAdmissionCode(error.InnerException?.Message ?? "") }.Concat(parserFaults));
        }
    }

    private static void AssertLegacySkillsRefusal(ReadyContext source, WorkspacePrivateRuleSourceClosure closure,
        string expectedFailure)
    {
        var decoded = WorkspacePrivateRuleSourceClosure.DecodeForRestore(
            closure.ExportPrivateBytes(), closure.Binding, source.Queries, default);
        var capture = decoded.Captures[decoded.CurrentEnvironment!.CaptureDigest];
        var workspace = decoded.Snapshot.Workspace;
        using var recovery = new WorkspacePrivateRuleSourceClosure.ObservationRecovery(
            decoded, source.Queries);
        var stored = new WorkspaceStoredDocument(workspace.Id, workspace.Document,
            workspace.ContentRevision, workspace.SavedRevision, workspace.LastUpdatedUtc)
            .WithValidatedCreationReceiptHistory(recovery);
        // Explicit old interpretation keeps its refusal. Bone Density reaches
        // V7's saved-effect guard before its selected-ware guard; both stay closed.
        var current = new CharacterCurrentRuleEnvironmentContext(stored, capture, source.Queries,
            CharacterCurrentRuleStage.Career, CurrentCharacterRuleSourceSemantics.ProfileV7,
            CurrentCharacterRuleSourceSemantics.FingerprintV7);
        var resolution = capture.CreateCurrentEnvironmentResolution(current.SemanticsProfile, current.SemanticsFingerprint);
        Assert.IsNotNull(resolution);
        using var evaluation = (resolution as IRetainedCurrentRuleEvaluationIssuer2764)?.BeginRetainedEvaluation2764(current);
        Assert.AreEqual(expectedFailure, UnprunedSkillsFailure(current, resolution));
    }

    private static string? UnprunedSkillsFailure(CharacterCurrentRuleEnvironmentContext current,
        CharacterCreationRuleSourceResolution resolution)
    {
        // Test-only access to the existing read and validation hook, immediately
        // before the wrapper discards incomplete reports. It opens the same real
        // retained source scope and specialization scope as production. Never
        // manufacture a context/report, change a guard or issue an admission.
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var read = resolution.GetType().GetMethod("ReadCurrentCatalog", flags);
        var validate = resolution.GetType().GetMethod("ValidateCurrentSkillsCatalog", flags);
        if (read is null || validate is null) return "current-skills-probe-hook-unavailable";
        try
        {
            var input = read.Invoke(resolution, [current, CharacterCurrentRuleDomain.Skills, CancellationToken.None])
                as CharacterCurrentRuleCatalogInput;
            if (input is null) return "current-skills-probe-input-unavailable";
            object?[] arguments = [current, input, CancellationToken.None, null];
            validate.Invoke(resolution, arguments);
            if (arguments[3] is not CharacterCurrentRuleCatalogValidation validation)
                return "current-skills-probe-source-unavailable";
            if (validation.IsComplete) return null;
            var codes = validation.Input.Blockers.Concat(validation.Blockers)
                .Select(FixedAdmissionCode).Distinct().ToArray();
            return codes.Length == 0 ? "current-skills-probe-incomplete-without-code" : string.Join(", ", codes);
        }
        catch (TargetInvocationException error)
        {
            return "current-skills-probe-exception: " + FixedAdmissionCode(error.InnerException?.Message ?? "");
        }
    }
    private static string CoreRoot()
    {
        for (DirectoryInfo? root = new(AppContext.BaseDirectory); root is not null; root = root.Parent)
            if (File.Exists(Path.Combine(root.FullName, "Chummer", "data", "cyberware.xml"))) return root.FullName;
        throw new DirectoryNotFoundException("Canonical rule data is missing.");
    }

    private sealed class Target : IDisposable
    {
        internal string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("chummer-create-augmentation-restore-").FullName;
        internal Owners Owners { get; } = new();
        internal FileWorkspaceStore Store { get; }
        internal Target(ReadyContext source, bool retained = false, RestoreFault? fault = null)
            => Store = retained ? FileWorkspaceStore.CreateWithRetainedRuleSources(Directory, source.Queries)
                : fault is null ? new(Directory) : new(Directory, fault);
        internal WorkspaceStoredDocument Read(CharacterWorkspaceId id)
        {
            var result = new FileWorkspaceStore(Directory).Get(id);
            Assert.IsNotNull(result.Value, result.Error);
            return result.Value;
        }
        internal string RecordPath(CharacterWorkspaceId id) => Path.Combine(Directory, "workspaces", id.Value + ".json");
        public void Dispose() => System.IO.Directory.Delete(Directory, true);
    }

    private sealed class SwitchableResolver(ICharacterSourceDataResolver inner) : ICharacterSourceDataResolver
    {
        internal bool Missing { get; set; }
        public ICharacterSourceDataContext? TryCreateContext(string xml) => Missing ? null : inner.TryCreateContext(xml);
    }

    private sealed class RestoreFault : IFileWorkspaceStoreFaultInjector
    {
        internal Action? AfterFlush { get; set; }
        internal int Flushes { get; private set; }
        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string temporaryPath)
        {
            if (stage != FileWorkspaceStoreFaultStage.AfterTempFileFlushed) return;
            Flushes++;
            AfterFlush?.Invoke();
        }
    }
}
