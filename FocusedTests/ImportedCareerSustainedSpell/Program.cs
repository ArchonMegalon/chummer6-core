using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;

// Uses real Core APIs and a synthetic, previously exported private source closure.
// The fixture is supplied explicitly; it is never downloaded or reconstructed from totals.
internal static class Program
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static int checks;
    private static string proof = "";

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length != 6)
                throw new ArgumentException("phase state-directory proof-directory runner.archive binding.json spell-name");
            string phase = args[0], state = Path.GetFullPath(args[1]);
            proof = Path.GetFullPath(args[2]);
            Directory.CreateDirectory(proof);
            var binding = JsonSerializer.Deserialize<WorkspacePrivateRuleSourceClosureBinding>(File.ReadAllText(args[4]))!;
            var owners = new LocalOwnerContextAccessor();
            var owner = owners.Capture();
            Check(binding.OwnerId == owner.Owner.NormalizedValue, "fixture uses local test owner");
            var queries = new XmlCharacterFileQueries(new CharacterFileService());
            var store = FileWorkspaceStore.CreateWithRetainedRuleSources(state, queries);
            var sources = new NoAmbientSources();
            var service = new WorkspaceCharacterSustainedSpellService(store, sources, owners);
            var id = binding.WorkspaceId;

            if (phase == "import")
            {
                Check(store.List(owner.Owner).Count == 0, "fresh target; no repeated restore");
                var restore = new WorkspacePrivateRuleSourceClosureRestoreService(store, owners, queries);
                using var review = restore.ReviewWithPreview(owner, File.ReadAllBytes(args[3]), binding);
                Write("import-review", review.Result);
                Check(review.Result.Outcome == WorkspaceContinuationRestoreOutcome.Available,
                    "real public restore admits frozen Career fixture");
                Check(review.PreviewContinuation?.Snapshot.Workspace.Document.RulesetId == "sr5"
                    && XDocument.Parse(review.PreviewContinuation.Snapshot.Workspace.Document.Content)
                        .Root!.Element("created")?.Value.ToLowerInvariant() == "true", "SR5 Career context");
                var result = restore.Confirm(review, true);
                Write("import-confirm", result);
                Check(result.Outcome == WorkspaceContinuationRestoreOutcome.Applied, "one explicit restore");
            }
            else
            {
                Chummer.Application.Workspaces.WorkspaceStoredDocument ReadSaved() => store.WithCurrentRuleEnvironment(
                    owners, owner, id, (current, _) => current);
                var saved = ReadSaved();
                Check(saved.Id == id, "saved workspace readable with its retained rules");
                Check(saved.SavedRevision == saved.ContentRevision, "saved Career revision retained");
                var beforeFiles = Tree(state);
                var catalog = service.Read(owner, id);
                Write(phase + "-catalog", catalog);
                if (phase == "baseline")
                {
                    Check(catalog.Outcome == CharacterSustainedSpellOutcome.Unavailable, "baseline reproduces missing imported sustained catalog");
                    Check(Tree(state) == beforeFiles, "baseline refusal is read-only");
                }
                else if (phase == "exercise")
                {
                    Check(catalog.Outcome == CharacterSustainedSpellOutcome.Available && catalog.Catalog is not null,
                        "public sustained catalog uses admitted frozen Career environment");
                    var view = catalog.Catalog!;
                    var option = view.Preparation.Options.Single(o => o.DisplayName == args[5]);
                    Check(view.Preparation.Objects.Count == 0 && view.Preparation.DicePoolPenalty == 0, "no preexisting sustained casts");
                    using (var persisted = JsonDocument.Parse(File.ReadAllText(
                        Directory.GetFiles(state, id.Value + ".json", SearchOption.AllDirectories).Single())))
                        Check(!persisted.RootElement.TryGetProperty("AuxiliaryState", out var auxiliary)
                            || auxiliary.ValueKind == JsonValueKind.Null, "fixture covers legacy null auxiliary-state save");
                    var environmentBefore = EnvironmentBinding();
                    Check(environmentBefore.ExecutionProfile is not null && environmentBefore.RequiredAssets.Count > 0,
                        "selected frozen semantics and assets present");
                    Write("environment-before", environmentBefore);
                    var request = new CharacterSustainedSpellPreparationRequest(option.SpellId, 3, 2);
                    var foreign = owner with { AuthorityInstanceId = Guid.NewGuid().ToString("N") };
                    Check(service.Preview(foreign, view.Binding, Guid.NewGuid(), request).Outcome == CharacterSustainedSpellOutcome.Conflict,
                        "stale owner stamp refused");
                    var otherOwner = owner with { Owner = new("different-test-owner") };
                    Check(service.Preview(otherOwner, view.Binding, Guid.NewGuid(), request).Outcome == CharacterSustainedSpellOutcome.Conflict,
                        "different owner refused");
                    Check(service.Preview(owner, view.Binding with { Preparation = view.Binding.Preparation with
                        { ContentRevision = saved.ContentRevision + 1 } }, Guid.NewGuid(), request).Outcome == CharacterSustainedSpellOutcome.Conflict,
                        "stale displayed revision refused");
                    Check(service.Preview(owner, view.Binding, Guid.NewGuid(), request with { SpellId = Guid.NewGuid() })
                        .Outcome == CharacterSustainedSpellOutcome.Conflict, "unknown spell cannot become a choice");
                    var preview = service.Preview(owner, view.Binding, Guid.NewGuid(), request);
                    Check(preview.Outcome == CharacterSustainedSpellOutcome.Available && preview.Command is not null, "manual Force 3 preview");
                    var first = preview.Command!;
                    Check(first.Review.Request == request && first.Review.DicePoolPenaltyBefore == 0
                        && first.Review.DicePoolPenaltyAfter == -2
                        && first.Review.SheetAuthorityBefore != first.Review.SheetAuthorityAfter, "Core computes explicit selection and minus two impact");
                    Check(service.Confirm(owner, first, CharacterSustainedSpellTransaction.CommandDigest(first)).Outcome
                        == CharacterSustainedSpellOutcome.Conflict, "unconfirmed preview cannot commit");
                    Check(Tree(state) == beforeFiles, "preview and refused requests change no persisted bytes");

                    var cancelled = first with { ExplicitlyConfirmed = true };
                    string cancelDigest = CharacterSustainedSpellTransaction.CommandDigest(cancelled);
                    var cancellation = service.Cancel(owner, cancelled, cancelDigest);
                    Write("cancellation", cancellation);
                    Check(cancellation.Outcome == CharacterSustainedSpellOutcome.Cancelled
                        && cancellation.Cancellation?.CommandDigest == cancelDigest
                        && CharacterSustainedSpellTransaction.ValidCancellation(cancellation.Cancellation), "exact cancellation receipt");
                    Check(Same(saved, ReadSaved()), "cancel preserves character, auxiliary state and revision");
                    string afterCancel = Tree(state);
                    Check(service.Confirm(owner, cancelled, cancelDigest).Outcome == CharacterSustainedSpellOutcome.Cancelled,
                        "cancelled original cannot commit");
                    Check(Tree(state) == afterCancel, "cancelled confirm does not write");

                    var next = service.Preview(owner, view.Binding, Guid.NewGuid(), request);
                    Check(next.Command is not null, "fresh review after cancellation");
                    var command = next.Command! with { ExplicitlyConfirmed = true };
                    var stale = command with { OperationId = Guid.NewGuid() };
                    string digest = CharacterSustainedSpellTransaction.CommandDigest(command);
                    Write("original-command", command);
                    var applied = service.Confirm(owner, command, digest);
                    Write("confirmation", applied);
                    Check(applied.Outcome == CharacterSustainedSpellOutcome.Applied && applied.Receipt is not null, "one explicit confirmed registration");
                    var after = ReadSaved();
                    Check(after.ContentRevision == saved.ContentRevision + 1 && after.SavedRevision == after.ContentRevision,
                        "single atomic saved revision increment");
                    Check(applied.Receipt!.Command == command && applied.Receipt.CommandDigest == digest
                        && applied.Receipt.CommittedRevision == after.ContentRevision
                        && applied.Receipt.PayloadDigestAfter == Sha(after.Document.Content)
                        && applied.Receipt.ReceiptDigest == CharacterSustainedSpellTransaction.ReceiptDigest(applied.Receipt), "exact command, payload and receipt identity");
                    Check(Same(after.LocalHistory, saved.LocalHistory), "local/imported history preserved");
                    Check(Same(after.Document.AuxiliaryState with { CharacterSustainedSpellReceipts = saved.Document.AuxiliaryState.CharacterSustainedSpellReceipts },
                        saved.Document.AuxiliaryState), "all unrelated auxiliary choices preserved");
                    var oldXml = XDocument.Parse(saved.Document.Content);
                    var newXml = XDocument.Parse(after.Document.Content);
                    var objects = newXml.Root!.Element("sustainedobjects")!;
                    var added = objects.Elements("sustainedobject").Single();
                    Check(added.Element("force")?.Value == "3" && added.Element("nethits")?.Value == "2"
                        && added.Element("self")?.Value == "true", "one explicit self-sustained Force 3 cast");
                    objects.Remove();
                    oldXml.Root!.Element("sustainedobjects")?.Remove();
                    Check(XNode.DeepEquals(oldXml, newXml), "complete imported character preserved apart from the cast");
                    var environmentAfter = EnvironmentBinding();
                    Check(environmentBefore.ExecutionProfile == environmentAfter.ExecutionProfile
                        && environmentBefore.ExecutionProfileFingerprint == environmentAfter.ExecutionProfileFingerprint
                        && environmentBefore.CompatibilityProfile == environmentAfter.CompatibilityProfile
                        && Same(environmentBefore.RequiredAssets, environmentAfter.RequiredAssets), "exact frozen rule provenance retained");
                    Write("environment-after", environmentAfter);
                    string committed = Tree(state);
                    Check(service.Confirm(owner, stale, CharacterSustainedSpellTransaction.CommandDigest(stale)).Outcome
                        == CharacterSustainedSpellOutcome.Conflict, "genuinely stale pre-commit command cannot mutate newer revision");
                    var recorded = service.Lookup(owner, CharacterSustainedSpellTransaction.Original(command));
                    Check(recorded.Outcome == CharacterSustainedSpellOutcome.Recorded && Same(recorded.Receipt, applied.Receipt), "lookup returns exact original receipt");
                    Check(Tree(state) == committed, "stale confirm and original lookup are read-only");
                    Write("saved", new SavedProof(after.ContentRevision, after.SavedRevision, Sha(after.Document.Content), applied.Receipt));
                }
                else if (phase == "reopen")
                {
                    var expected = JsonSerializer.Deserialize<SavedProof>(File.ReadAllText(Path.Combine(proof, "saved.json")))!;
                    Check(saved.ContentRevision == expected.Revision && saved.SavedRevision == expected.SavedRevision
                        && Sha(saved.Document.Content) == expected.PayloadDigest, "cold process reopens exact saved payload and revisions");
                    Check(catalog.Outcome == CharacterSustainedSpellOutcome.Available && catalog.Catalog is not null, "cold frozen catalog available");
                    var row = catalog.Catalog!.Preparation.Objects.Single();
                    Check(row.DisplayName == args[5] && row.Force == 3 && row.NetHits == 2 && row.SelfSustained
                        && catalog.Catalog.Preparation.DicePoolPenalty == -2, "cold read retains explicit Force 3 and Core minus two modifier");
                    var recorded = service.Lookup(owner, CharacterSustainedSpellTransaction.Original(expected.Receipt.Command));
                    Check(recorded.Outcome == CharacterSustainedSpellOutcome.Recorded && Same(recorded.Receipt, expected.Receipt), "cold exact receipt lookup");
                    Check(Tree(state) == beforeFiles, "cold read and lookup are read-only");
                }
                else throw new ArgumentException("Unknown phase");
            }
            Check(sources.Reads == 0, "ambient source resolver was never consulted");
            Write(phase + "-result", new { checks, phase, processId = System.Environment.ProcessId });
            return 0;

            WorkspaceCurrentRuleEnvironmentBinding EnvironmentBinding()
                => store.ExportCurrentRuleEnvironmentClosure(owners, owner, id,
                    WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, sources).InspectCurrentEnvironment()!;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private sealed record SavedProof(long Revision, long SavedRevision, string PayloadDigest, CharacterSustainedSpellReceipt Receipt);
    private sealed class NoAmbientSources : ICharacterSourceDataResolver
    {
        public int Reads { get; private set; }
        public ICharacterSourceDataContext? TryCreateContext(string xml)
        { Reads++; throw new InvalidOperationException("Frozen route consulted ambient sources"); }
    }
    private static string Sha(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string Tree(string path) => string.Join("\n", Directory.GetFiles(path, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(p => Path.GetRelativePath(path, p) + ":" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(p)))));
    private static bool Same<T>(T first, T second) => JsonSerializer.Serialize(first) == JsonSerializer.Serialize(second);
    private static void Write(string name, object value) => File.WriteAllText(Path.Combine(proof, name + ".json"), JsonSerializer.Serialize(value, Json));
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); checks++; Console.WriteLine("PASS " + message); }
}
