using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;

namespace Chummer.Tests;

public sealed partial class CharacterCareerInitiationTests
{
    private static readonly Guid StockQuickening = new("4ea558ed-0fe8-4b9e-b2fa-afffb3eb2476");
    private static readonly Guid StockQuickeningArt = new("022c5efc-cd66-4e6e-8031-800a614d1cd8");
    private static readonly Guid StockStructuredSpellcasting = new("5159ae63-7251-4c33-a6f9-77f6a06fa349");

    [TestMethod]
    public void Imported_grade_environment_supplies_the_normal_cold_initiation_lookup()
    {
        string directory = Path.Combine(Path.GetTempPath(), "chummer-persisted-grade-" + Guid.NewGuid().ToString("N"));
        try
        {
            PreparePersistedGradeEnvironment(directory);
            AdvancePersistedGradeEnvironment(directory);
            ReopenPersistedGradeEnvironment(directory);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [TestMethod]
    public void Stock_Quickening_keeps_its_owned_flag_through_a_retained_grade_and_cold_magic_read()
        => AssertStockMetamagicPersists(StockQuickening);

    [TestMethod]
    public void Stock_Structured_Spellcasting_keeps_its_owned_drain_through_a_retained_grade_and_cold_magic_read()
        => AssertStockMetamagicPersists(StockStructuredSpellcasting);

    [TestMethod]
    public void Stock_Structured_Spellcasting_captures_real_Manabolt_drain()
    {
        string directory = Path.Combine(Path.GetTempPath(), "chummer-persisted-casting-" + Guid.NewGuid().ToString("N"));
        try
        {
            PreparePersistedGradeEnvironmentCore(directory, StockStructuredSpellcasting, learnManaboltForCasting: true);
            var fixture = LoadGradeFixture(directory);
            Assert.IsFalse(Directory.Exists(fixture.RemovedSources));
            Assert.IsFalse(fixture.Binding.OrderedCustomSources.Any());
            string path = Path.Combine(directory, "store");
            var files = SnapshotGradeFiles(path);
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var queries = new XmlCharacterFileQueries(new CharacterFileService());
            var closure = OpenGradeStore(path).ExportPrivateRuleSourceClosure(owners, owners.Capture(),
                fixture.Workspace, WorkspacePrivateRuleSourceClosureBinding.MaximumBytes);
            var decoded = WorkspacePrivateRuleSourceClosure.DecodeForRestore(
                closure.ExportPrivateBytes(), closure.Binding, queries, default);
            var environment = decoded.CurrentEnvironment!;
            var capture = decoded.Captures[environment.CaptureDigest];
            using var recovery = new WorkspacePrivateRuleSourceClosure.ObservationRecovery(decoded, queries);
            var workspace = decoded.Snapshot.Workspace;
            Assert.AreEqual(fixture.Character, workspace.Document.Content);
            var stored = new WorkspaceStoredDocument(workspace.Id, workspace.Document,
                workspace.ContentRevision, workspace.SavedRevision, workspace.LastUpdatedUtc)
                .WithValidatedCreationReceiptHistory(recovery);
            var current = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(stored, capture, queries);
            Assert.IsNotNull(current);
            var projection = CharacterSheetDerivedQuery.ParseImportedCareer5688(current, projectUninjured: true);
            Assert.IsTrue(projection.IsCurrent, projection.Sheet.UnavailableReason);
            var grades = projection.Owners!.RetainedGrades5719;
            Assert.IsNotNull(grades);
            Assert.AreEqual(1, grades.Grade);
            Assert.AreEqual(StockStructuredSpellcasting, grades.Owners.Single().SourceId);
            Assert.AreEqual(fixture.EffectOwner, grades.Owners.Single().Id);
            var skill = projection.Sheet.Skills.Single(row => row.Name == "Spellcasting");
            Assert.AreEqual("MAG", skill.Attribute);
            Assert.IsTrue(skill.LearnedRating > 0 && skill.EffectiveRating > 0);
            Assert.IsNull(skill.UnavailableReason);
            Assert.IsNotNull(projection.Casting);
            var casting = SessionPlayCasting.Project(projection.Casting, [], wound: 0, sustaining: 0);
            Assert.AreEqual(0, casting.Blockers.Count, string.Join(";", casting.Blockers));
            var option = casting.Choices.Single();
            var choice = option.Choice;
            var spell = XElement.Parse(workspace.Document.Content).Element("spells")!.Elements("spell").Single();
            Assert.AreEqual("Manabolt", choice.DisplayName);
            Assert.AreEqual("SR5", choice.SourceBook);
            Assert.AreEqual(Guid.Parse(spell.Element("guid")!.Value), choice.SpellId);
            Assert.AreEqual(Guid.Parse(spell.Element("sourceid")!.Value), choice.SourceId);
            Assert.AreEqual(projection.Sheet.AuthorityDigest, choice.SourceDigest);
            Assert.IsTrue(option.CastingPool is >= 1 and <= 200);
            Assert.IsTrue(choice.Magic * 2 >= 7 && choice.DrainResistancePool is >= 0 and <= 200);
            var resolution = capture.CreateCurrentEnvironmentResolution(environment.ExecutionProfile!, environment.ExecutionProfileFingerprint!);
            Assert.IsNotNull(resolution);
            var context = resolution.Resolver.TryCreateContext(workspace.Document.Content) as ICharacterSheetOwnerSourceContext;
            Assert.IsNotNull(context);
            Assert.IsTrue(context.TryResolveSheetOwnerSource("Spell", choice.SourceId, out var source));
            Assert.IsNotNull(source);
            var stock = XElement.Parse(source.SourceXml);
            Assert.AreEqual("F-3", stock.Element("dv")!.Value);
            Assert.IsTrue(CharacterDirectSpellRules5296.TryReadSource(stock, out int stockAdjustment, out _));
            Assert.AreEqual(-3, stockAdjustment);
            Assert.AreEqual("F-4", choice.DrainExpression);
            Assert.AreEqual(stockAdjustment - 1, choice.DrainAdjustment);
            Assert.AreEqual(4, CharacterDirectSpellRules5296.DrainValue(7, stockAdjustment));
            Assert.AreEqual(3, SessionPlayCasting.Describe(option, 7).DrainValue);
            Assert.AreEqual(2, SessionPlayCasting.Describe(option, 1).DrainValue);
            AssertGradeFiles(files, path);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [DataTestMethod]
    [DataRow("descriptor-alias")]
    [DataRow("drain-value")]
    [DataRow("positive-grade")]
    [DataRow("custom-extended")]
    public void Imported_Priority_rejects_tampered_Core_spell_rows_without_confirmation_or_writes(string fault)
    {
        string directory = Path.Combine(Path.GetTempPath(), "chummer-persisted-casting-refusal-" + Guid.NewGuid().ToString("N"));
        try
        {
            PreparePersistedGradeEnvironmentCore(directory, StockStructuredSpellcasting,
                learnManaboltForCasting: true, savedSpellFault: fault);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static void AssertStockMetamagicPersists(Guid sourceId)
    {
        bool structured = sourceId == StockStructuredSpellcasting;
        string sourceName = structured ? "Structured Spellcasting" : "Quickening";
        string sourceBook = structured ? "FA" : "SR5";
        string effectType = structured ? "DrainValue" : "QuickeningMetamagic";
        string directory = Path.Combine(Path.GetTempPath(), "chummer-persisted-stock-metamagic-" + Guid.NewGuid().ToString("N"));
        try
        {
            PreparePersistedGradeEnvironmentCore(directory, stockMetamagic: sourceId);
            var fixture = LoadGradeFixture(directory);
            Assert.IsFalse(Directory.Exists(fixture.RemovedSources));
            Assert.IsFalse(fixture.Binding.OrderedCustomSources.Any(), "The stock case must not enable house-rule sources.");
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var ambient = new NoAmbientGradeSources();
            string path = Path.Combine(directory, "store");
            var store = OpenGradeStore(path);
            var before = store.WithCurrentRuleEnvironment(owners, owners.Capture(), fixture.Workspace, (current, _) => current);
            var original = XElement.Parse(before.Document.Content, LoadOptions.PreserveWhitespace);
            Assert.AreEqual("1", original.Element("initiategrade")!.Value);
            Assert.AreEqual("87", original.Element("karma")!.Value);
            Assert.AreEqual(1, original.Element("expenses")!.Elements().Count());
            var instance = original.Element("metamagics")!.Elements("metamagic").Single();
            Assert.AreEqual(sourceId.ToString("D"), instance.Element("sourceid")!.Value);
            Assert.AreEqual(fixture.EffectOwner.ToString("D"), instance.Element("guid")!.Value);
            Assert.AreEqual("1", instance.Element("grade")!.Value);
            if (structured) Assert.IsFalse(original.Element("arts")!.Elements("art").Any());
            else Assert.AreEqual(StockQuickeningArt.ToString("D"), original.Element("arts")!.Elements("art").Single().Element("sourceid")!.Value);
            string instanceXml = instance.ToString(SaveOptions.DisableFormatting);
            var flag = original.Element("improvements")!.Elements("improvement").Single(x =>
                x.Element("improvementttype")!.Value == effectType);
            Assert.AreEqual(fixture.EffectOwner.ToString("D"), flag.Element("sourcename")!.Value);
            Assert.AreEqual("Metamagic", flag.Element("improvementsource")!.Value);
            if (structured)
            {
                Assert.AreEqual("", flag.Element("improvedname")!.Value);
                Assert.AreEqual("-1", flag.Element("val")!.Value);
            }
            string flagXml = flag.ToString(SaveOptions.DisableFormatting);
            Assert.AreEqual(flagXml, CharacterCareerInitiationProjection.OwnedEffects(original, fixture.EffectOwner)
                .Single().ToString(SaveOptions.DisableFormatting));
            string firstReceipt = JsonSerializer.Serialize(before.Document.AuxiliaryState.CharacterCareerInitiationTransactions!
                .Single(row => row.Plan.TransactionId == fixture.First.TransactionId));

            var files = SnapshotGradeFiles(path);
            var service = new OwnerBoundCharacterCareerInitiationService(store, owners, new CharacterCareerInitiationAuthorityResolver(ambient));
            var quote = service.Read(owners.Capture(), fixture.Workspace, BenefitSelection(Masking));
            Assert.IsNotNull(quote);
            Assert.IsTrue(quote.CanApply, string.Join(";", quote.Blockers));
            Assert.AreEqual(1, quote.CurrentGrade);
            Assert.AreEqual(2, quote.NextGrade);
            Assert.AreEqual(16, quote.KarmaCost);
            // Neither fixed bonus contains Rating. Revalidate it at the next
            // grade, without rewriting the existing instance or its effect.
            Assert.IsNull(quote.RecompiledMetamagics);
            var priorSource = quote.Benefits.Single(x => x.SourceId == sourceId);
            AssertGradeFiles(files, path);
            var plan = new CharacterCareerInitiationPlan(Guid.NewGuid(), quote, Date);
            var result = service.Commit(owners.Capture(), plan);
            Assert.AreEqual(CharacterCareerInitiationOutcome.Applied, result.Outcome, result.Error);
            var after = store.WithCurrentRuleEnvironment(owners, owners.Capture(), fixture.Workspace, (current, _) => current);
            var advanced = XElement.Parse(after.Document.Content, LoadOptions.PreserveWhitespace);
            Assert.IsFalse(ReadGradeEnvironment(path, fixture.Workspace).OrderedCustomSources.Any());
            Assert.AreEqual("2", advanced.Element("initiategrade")!.Value);
            Assert.AreEqual("71", advanced.Element("karma")!.Value);
            Assert.AreEqual(2, advanced.Element("expenses")!.Elements().Count());
            Assert.AreEqual(2, advanced.Element("metamagics")!.Elements("metamagic").Count());
            Assert.AreEqual(instanceXml, advanced.Element("metamagics")!.Elements("metamagic")
                .Single(x => x.Element("guid")!.Value == fixture.EffectOwner.ToString("D")).ToString(SaveOptions.DisableFormatting));
            Assert.AreEqual(flagXml, advanced.Element("improvements")!.Elements("improvement")
                .Single(x => x.Element("improvementttype")!.Value == effectType).ToString(SaveOptions.DisableFormatting));
            Assert.AreEqual(flagXml, CharacterCareerInitiationProjection.OwnedEffects(advanced, fixture.EffectOwner)
                .Single().ToString(SaveOptions.DisableFormatting));
            Assert.IsNull(advanced.Element("sustainedspells"));
            Assert.AreEqual(firstReceipt, JsonSerializer.Serialize(after.Document.AuxiliaryState.CharacterCareerInitiationTransactions!
                .Single(row => row.Plan.TransactionId == fixture.First.TransactionId)));
            Assert.AreEqual(0, ambient.Reads);

            var cold = OpenGradeStore(path);
            var coldAmbient = new NoAmbientGradeSources();
            var reader = new OwnerBoundCharacterCareerMagicReader(cold, owners, coldAmbient,
                new OwnerBoundCharacterCareerPowerService(cold, owners, new OwnerManagedCareerPowerAuthorityResolver(coldAmbient)));
            files = SnapshotGradeFiles(path);
            byte[] record = File.ReadAllBytes(GradeRecordPath(path, fixture.Workspace));
            // This fresh store's first Magic read needs neither a quote nor a receipt replay.
            var magic = reader.Read(owners.Capture(), fixture.Workspace);
            Assert.IsNotNull(magic);
            Assert.IsTrue(magic.Applicable && magic.AllowsOwnerManagedTransactions);
            Assert.AreEqual(0, magic.Blockers.Count, string.Join(";", magic.Blockers));
            Assert.IsNotNull(magic.OwnedMetamagics);
            Assert.AreEqual(2, magic.OwnedMetamagics.Count);
            var owned = magic.OwnedMetamagics.Single(row => row.InstanceId == fixture.EffectOwner);
            Assert.AreEqual(sourceId, owned.SourceId);
            Assert.AreEqual(instanceXml, owned.InstanceXml);
            var source = XElement.Parse(owned.SourceXml);
            Assert.AreEqual(sourceId.ToString("D"), source.Element("id")!.Value);
            Assert.AreEqual(sourceName, source.Element("name")!.Value);
            Assert.AreEqual(sourceBook, source.Element("source")!.Value);
            if (structured) Assert.AreEqual("44", source.Element("page")!.Value);
            Assert.IsTrue(XNode.DeepEquals(new XElement("bonus", structured
                ? new XElement("drainvalue", -1) : new XElement("quickeningmetamagic")), source.Element("bonus")));
            Assert.AreEqual(priorSource.SourceXml, owned.SourceXml);
            Assert.AreEqual(flagXml, owned.EffectsBefore.Single());
            CollectionAssert.AreEqual(owned.EffectsBefore.ToArray(), owned.EffectsAfter.ToArray());
            Assert.AreEqual(1, magic.OwnedMetamagics.SelectMany(row => row.EffectsAfter)
                .Count(effect => XElement.Parse(effect).Element("improvementttype")!.Value == effectType));
            Assert.AreEqual(JsonSerializer.Serialize(magic), JsonSerializer.Serialize(reader.Read(owners.Capture(), fixture.Workspace)));
            var reread = cold.WithCurrentRuleEnvironment(owners, owners.Capture(), fixture.Workspace, (current, _) => current);
            Assert.AreEqual(after.Document.Content, reread.Document.Content);
            Assert.AreEqual(after.Document.AuxiliaryStateDigest, reread.Document.AuxiliaryStateDigest);
            Assert.AreEqual(after.ContentRevision, reread.ContentRevision);
            Assert.AreEqual(after.SavedRevision, reread.SavedRevision);
            Assert.AreEqual(JsonSerializer.Serialize(after.Document.AuxiliaryState.CharacterCareerInitiationTransactions),
                JsonSerializer.Serialize(reread.Document.AuxiliaryState.CharacterCareerInitiationTransactions));
            CollectionAssert.AreEqual(record, File.ReadAllBytes(GradeRecordPath(path, fixture.Workspace)));
            AssertGradeFiles(files, path);
            cold.WithCurrentRuleEnvironment(owners, owners.Capture(), fixture.Workspace, (current, retained) =>
            {
                var context = retained.TryCreateContext(current.Document.Content)!;
                Assert.IsTrue(((ICharacterCareerInitiationSourceContext)context).TryResolveCareerInitiationSources(out var sources));
                var settings = CharacterCareerInitiationProjection.Parse(sources!.SettingsXml, "settings");
                var root = XElement.Parse(current.Document.Content, LoadOptions.PreserveWhitespace);
                Assert.AreEqual(2, CharacterCareerInitiationProjection.ReadCurrentGrades5719(root, settings, context).Grade);
                foreach (var (field, value) in new[]
                {
                    ("val", "-2"), ("improvedname", "Spellcasting"), ("improvementsource", "Quality"),
                    ("sourcename", Guid.NewGuid().ToString("D"))
                })
                {
                    var tampered = new XElement(root);
                    CharacterCareerInitiationProjection.OwnedEffects(tampered, fixture.EffectOwner).Single().SetElementValue(field, value);
                    Assert.ThrowsExactly<InvalidDataException>(() => CharacterCareerInitiationProjection.ReadCurrentGrades5719(tampered, settings, context));
                }
                var rebound = new XElement(root);
                rebound.Element("metamagics")!.Elements("metamagic")
                    .Single(x => x.Element("guid")!.Value == fixture.EffectOwner.ToString("D"))
                    .SetElementValue("sourceid", structured ? StockQuickening : StockStructuredSpellcasting);
                Assert.ThrowsExactly<InvalidDataException>(() => CharacterCareerInitiationProjection.ReadCurrentGrades5719(rebound, settings, context));
                return true;
            });
            foreach (string fault in new[] { "missing", "foreign", "stale", "owner", "digest", "source", "source-missing" })
                AssertBadGradeBinding(directory, fault, owners, fixture, plan);
            var staleOwner = owners.Capture();
            owners.Set(new OwnerScope("foreign-stock-magic-reader"));
            Assert.IsNull(reader.Read(staleOwner, fixture.Workspace));
            Assert.IsNull(reader.Read(owners.Capture(), fixture.Workspace));
            owners.Set(OwnerScope.LocalSingleUser);
            Assert.IsNull(reader.Read(staleOwner, fixture.Workspace), "Returning to an owner must not revive an old read stamp.");
            AssertGradeFiles(files, path);
            Assert.AreEqual(0, coldAmbient.Reads);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [TestMethod]
    public void Ordinary_cold_magic_read_authenticates_Quickening_after_a_second_grade_without_spending()
    {
        using var f = new Fixture();
        var stamp = f.Owners.Capture();
        var quote = f.Read(new(StockQuickening, AcceptObligations: true) { ArtSourceId = StockQuickeningArt });
        Assert.IsTrue(quote.CanApply, string.Join(";", quote.Blockers));
        var first = f.Service.Commit(stamp, new(Guid.NewGuid(), quote, Date));
        Assert.AreEqual(CharacterCareerInitiationOutcome.Applied, first.Outcome, first.Error);
        var next = f.Service.Commit(stamp, f.Plan(Masking));
        Assert.AreEqual(CharacterCareerInitiationOutcome.Applied, next.Outcome, next.Error);
        var before = f.Saved();
        var root = XElement.Parse(before.Document.Content);
        Assert.AreEqual("71", root.Element("karma")!.Value);
        Assert.AreEqual(2, root.Element("expenses")!.Elements().Count());
        var flag = root.Element("improvements")!.Elements("improvement")
            .Single(row => row.Element("improvementttype")?.Value == "QuickeningMetamagic");
        var snapshot = SnapshotGradeFiles(f.StorePath);
        var store = new FileWorkspaceStore(f.StorePath);
        var sources = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(f.Root, f.Root, null));
        var reader = new OwnerBoundCharacterCareerMagicReader(store, f.Owners, sources,
            new OwnerBoundCharacterCareerPowerService(store, f.Owners, new OwnerManagedCareerPowerAuthorityResolver(sources)));
        var read = reader.Read(stamp, f.Id);
        Assert.IsNotNull(read);
        Assert.IsFalse(read.IsAdept);
        Assert.AreEqual(0, read.Choices.Count);
        Assert.IsNotNull(read.OwnedMetamagics);
        Assert.AreEqual(2, read.OwnedMetamagics.Count);
        var owned = read.OwnedMetamagics.Single(x => x.SourceId == StockQuickening);
        Assert.AreEqual(flag.Element("sourcename")!.Value, owned.InstanceId.ToString("D"));
        Assert.AreEqual("1", XElement.Parse(owned.InstanceXml).Element("grade")!.Value);
        Assert.AreEqual(flag.ToString(SaveOptions.DisableFormatting), owned.EffectsAfter.Single());
        CollectionAssert.AreEqual(owned.EffectsBefore.ToArray(), owned.EffectsAfter.ToArray());
        AssertGradeFiles(snapshot, f.StorePath);

        var catalog = XDocument.Load(f.MetamagicPath);
        catalog.Descendants("metamagic").Single(x => x.Element("id")?.Value == StockQuickening.ToString("D"))
            .Element("bonus")!.RemoveNodes();
        catalog.Save(f.MetamagicPath);
        var changed = reader.Read(stamp, f.Id);
        Assert.IsNotNull(changed);
        Assert.IsNull(changed.OwnedMetamagics);
        f.Owners.Set(new OwnerScope("other-ordinary-magic-owner"));
        Assert.IsNull(reader.Read(stamp, f.Id));
        AssertGradeFiles(snapshot, f.StorePath);
    }

    [TestMethod]
    public void Magic_read_keeps_unavailable_owned_metamagics_distinct_from_an_empty_set()
    {
        using var f = new Fixture();
        var sources = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(f.Root, f.Root, null));
        var reader = new OwnerBoundCharacterCareerMagicReader(f.Store, f.Owners, sources,
            new OwnerBoundCharacterCareerPowerService(f.Store, f.Owners, new OwnerManagedCareerPowerAuthorityResolver(sources)));
        var read = reader.Read(f.Owners.Capture(), f.Id);
        Assert.IsNotNull(read);
        Assert.IsNull(read.OwnedMetamagics, "An ordinary read without retained grade proof must not claim an empty set.");
        var historical = JsonSerializer.SerializeToNode(read)!;
        Assert.IsNull(historical[nameof(CharacterCareerMagicRead.OwnedMetamagics)]);
        Assert.IsNull(historical.Deserialize<CharacterCareerMagicRead>()!.OwnedMetamagics);
        var empty = JsonSerializer.SerializeToNode(read with { OwnedMetamagics = [] })!;
        Assert.AreEqual(0, empty[nameof(CharacterCareerMagicRead.OwnedMetamagics)]!.AsArray().Count);
        Assert.AreEqual(0, empty.Deserialize<CharacterCareerMagicRead>()!.OwnedMetamagics!.Count);
    }

    [TestMethod]
    public void Retained_grade_two_source_change_after_staging_never_charges_or_records_a_purchase()
    {
        string directory = Path.Combine(Path.GetTempPath(), "chummer-persisted-grade-fence-" + Guid.NewGuid().ToString("N"));
        try
        {
            PreparePersistedGradeEnvironment(directory);
            var fixture = LoadGradeFixture(directory);
            Assert.IsFalse(Directory.Exists(fixture.RemovedSources));
            string path = Path.Combine(directory, "store");
            string record = GradeRecordPath(path, fixture.Workspace);
            string archive = Path.Combine(path, fixture.Archives.Single().Key);
            byte[] originalSource = File.ReadAllBytes(archive);
            byte[] changedSource = originalSource.ToArray();
            changedSource[^1] ^= 1;
            bool staged = false, sourceChanged = false, replaced = false;
            var fault = new GradeEnvironmentFault((stage, target, temporary) =>
            {
                // Retained archive publications also invoke this hook. Wait for the workspace record.
                if (target != record) return;
                if (stage == FileWorkspaceStoreFaultStage.AfterTargetReplaced) replaced = true;
                if (stage != FileWorkspaceStoreFaultStage.AfterTempFileFlushed) return;
                Assert.IsFalse(staged, "The purchase must only stage once.");
                Assert.IsTrue(File.Exists(temporary));
                staged = true;
                File.WriteAllBytes(archive, changedSource);
                sourceChanged = GradeFileHash(archive) != fixture.Archives.Single().Value;
            });
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var ambient = new NoAmbientGradeSources();
            var store = FileWorkspaceStore.CreateWithRetainedRuleSources(path,
                new XmlCharacterFileQueries(new CharacterFileService()), fault);
            var service = new OwnerBoundCharacterCareerInitiationService(store, owners, new CharacterCareerInitiationAuthorityResolver(ambient));
            var before = store.WithCurrentRuleEnvironment(owners, owners.Capture(), fixture.Workspace, (current, _) => current);
            var quote = service.Read(owners.Capture(), fixture.Workspace, BenefitSelection(Masking));
            Assert.IsNotNull(quote);
            Assert.IsTrue(quote.CanApply, string.Join(";", quote.Blockers));
            Assert.AreEqual(1, quote.CurrentGrade);
            Assert.AreEqual(2, quote.NextGrade);
            Assert.AreEqual(16, quote.KarmaCost);
            var plan = new CharacterCareerInitiationPlan(Guid.NewGuid(), quote, Date);
            byte[] originalRecord = File.ReadAllBytes(record);
            CharacterCareerInitiationResult result;
            try { result = service.Commit(owners.Capture(), plan); }
            finally { if (staged) File.WriteAllBytes(archive, originalSource); }

            Assert.IsTrue(staged, "The authority change must occur after the workspace record is flushed.");
            Assert.IsTrue(sourceChanged, "The retained authority must actually change during the fault hook.");
            Assert.IsFalse(replaced, "Changed retained authority must prevent target replacement.");
            Assert.AreEqual(CharacterCareerInitiationOutcome.Unavailable, result.Outcome, result.Error);
            Assert.IsNull(result.Entry);
            CollectionAssert.AreEqual(originalRecord, File.ReadAllBytes(record), "The refused purchase must preserve the entire saved record.");
            var after = OpenGradeStore(path).WithCurrentRuleEnvironment(owners, owners.Capture(), fixture.Workspace, (current, _) => current);
            Assert.AreEqual(before.Document.Content, after.Document.Content, "Karma, expenses, grade and character data must remain unchanged.");
            Assert.AreEqual(before.Document.AuxiliaryStateDigest, after.Document.AuxiliaryStateDigest);
            Assert.AreEqual(before.ContentRevision, after.ContentRevision);
            Assert.AreEqual(before.SavedRevision, after.SavedRevision);
            Assert.IsFalse(after.Document.AuxiliaryState.CharacterCareerInitiationTransactions!
                .Any(entry => entry.Plan.TransactionId == plan.TransactionId), "The refused purchase must not leave a receipt.");
            foreach (var retained in fixture.Archives) Assert.AreEqual(retained.Value, GradeFileHash(Path.Combine(path, retained.Key)));
            Assert.AreEqual(0, ambient.Reads);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    // Also called by the retained small executable in three independent processes.
    internal static void PreparePersistedGradeEnvironment(string directory)
        => PreparePersistedGradeEnvironmentCore(directory);

    private static void PreparePersistedGradeEnvironmentCore(string directory, Guid? stockMetamagic = null,
        bool learnManaboltForCasting = false, string? savedSpellFault = null)
    {
        Assert.IsFalse(Directory.Exists(directory));
        Directory.CreateDirectory(directory);
        using var f = new Fixture();
        // Complete portable exports also capture sourcebook and vehicle catalogs.
        DirectoryInfo? dataRoot = new(AppDomain.CurrentDomain.BaseDirectory);
        while (dataRoot is not null && !File.Exists(Path.Combine(dataRoot.FullName, "Chummer", "data", "settings.xml")))
            dataRoot = dataRoot.Parent;
        Assert.IsNotNull(dataRoot);
        foreach (string file in Directory.EnumerateFiles(Path.Combine(dataRoot.FullName, "Chummer", "data"), "*.xml"))
        {
            string target = Path.Combine(f.Root, "Chummer", "data", Path.GetFileName(file));
            if (!File.Exists(target)) File.Copy(file, target);
        }
        if (stockMetamagic == StockStructuredSpellcasting) f.SetBooks("SR5", "SG", "FA");
        const string custom = "GradeEffectsFixture";
        if (stockMetamagic is null)
        {
            string customDirectory = Path.Combine(f.Root, "Chummer", "customdata", custom);
            Directory.CreateDirectory(customDirectory);
            File.WriteAllText(Path.Combine(customDirectory, "manifest.xml"),
                "<manifest><guid>dc8a808c-7805-4649-b7f0-d8e489b6e0bf</guid><version>1.0</version></manifest>");
            // Explicit house-rule fixture: this is not stock Centering.
            File.WriteAllText(Path.Combine(customDirectory, "amend_metamagic.xml"), $"""
                <chummer><metamagics><metamagic><id>{Centering}</id>
                <name amendoperation="replace">Centering (grade-effects fixture)</name>
                <bonus addifnotfound="True"><specificskill><name>Perception</name><bonus>Rating</bonus></specificskill></bonus>
                </metamagic></metamagics></chummer>
                """);
            string settingsPath = Path.Combine(f.Root, "Chummer", "data", "settings.xml");
            var settings = XDocument.Load(settingsPath);
            settings.Descendants("setting").Single(x => x.Element("id")?.Value == "223a11ff-80e0-428b-89a9-6ef1c243b8b6")
                .Element("customdatadirectorynames")!.ReplaceNodes(new XElement("customdatadirectoryname",
                    new XElement("directoryname", custom), new XElement("order", 0), new XElement("enabled", "True")));
            settings.Save(settingsPath);
        }
        f.Edit(root =>
        {
            if (stockMetamagic is null)
                root.Add(new XElement("customdatadirectorynames", new XElement("directoryname", custom)));
            root.SetElementValue("buildmethod", "Priority");
            root.SetElementValue("gameedition", "SR5");
            root.SetElementValue("createdversion", "5.225.0");
            root.SetElementValue("appversion", "5.225.0");
            root.SetElementValue("name", "Portable Grade Runner");
            root.SetElementValue("alias", "GradeEffects");
            root.SetElementValue("notes", "Synthetic portable runner <&> — preserve this metadata.");
            root.SetElementValue("metatype", "Human");
            root.SetElementValue("priorityspecial", "C");
            root.SetElementValue("prioritytalent", "Magician");
            root.SetElementValue("priorityskills", "A");
            root.SetElementValue("physicalcmfilled", 0);
            root.SetElementValue("stuncmfilled", 0);
            var metatype = XDocument.Load(Path.Combine(f.Root, "Chummer", "data", "metatypes.xml"))
                .Descendants("metatype").Single(x => x.Element("name")?.Value == "Human");
            root.SetElementValue("metatypeguid", metatype.Element("id")!.Value);
            foreach (string name in new[] { "BOD", "AGI", "REA", "STR", "CHA", "INT", "LOG", "WIL", "EDG" })
                root.Element("attributes")!.Add(new XElement("attribute", new XElement("name", name),
                    new XElement("base", 1), new XElement("karma", 0),
                    new XElement("metatypemin", metatype.Element(name.ToLowerInvariant() + "min")!.Value),
                    new XElement("metatypemax", metatype.Element(name.ToLowerInvariant() + "max")!.Value),
                    new XElement("metatypeaugmax", metatype.Element(name.ToLowerInvariant() + "aug")!.Value)));
            root.Element("attributes")!.Elements().Single(x => x.Element("name")?.Value == "MAGAdept").Remove();
            var mag = root.Element("attributes")!.Elements().Single(x => x.Element("name")?.Value == "MAG");
            mag.SetElementValue("metatypemin", 3);
            mag.SetElementValue("metatypeaugmax", 6);
            mag.SetElementValue("base", 2);
        });
        var fixtureSources = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(f.Root, f.Root, null));
        var fixtureContext = fixtureSources.TryCreateContext(f.Saved().Document.Content)!;
        Assert.IsTrue(fixtureContext.TryResolveCreationMagicResonanceAuthority(out var magicAuthority));
        var quality = magicAuthority.Talents.Single(x => x.Rank == "C" && x.Identity.TalentValue == "Magician").GrantedQualitySources!.Single();
        const string qualityOwner = "fcdeeb08-1c3a-401e-ac33-662c0acf2318";
        var effects = new List<XElement>();
        string extra = CharacterCreationAwakenedLegacyProjector.CompileBonus(XElement.Parse(quality.CanonicalSourceXml).Element("bonus"),
            quality.ForcedSelection, [], quality, qualityOwner, [], effects, []);
        Assert.IsTrue(CharacterCreationLegacySourceProjector.TryBuildHeritageQualityInstance(quality, qualityOwner, extra, out var savedQuality));
        var tradition = magicAuthority.Traditions.Single(x => x.Name == "Hermetic");
        Assert.IsTrue(CharacterCreationMagicResonanceFinalizationRules.TryProjectOption(tradition, 1, out var traditionSource));
        var savedTradition = CharacterCreationAwakenedLegacyProjector.ProjectTradition(traditionSource!, magicAuthority.AuthorityDigest, out _);
        f.Edit(root =>
        {
            root.Element("qualities")!.Add(savedQuality);
            root.Element("improvements")!.ReplaceNodes(effects);
            root.Add(savedTradition);
            root.SetElementValue("adeptpowerpoints", 0);
        });
        if (learnManaboltForCasting)
        {
            var manabolt = magicAuthority.Spells.Single(row => row.Name == "Manabolt" && row.SourceBook == "SR5");
            Assert.IsTrue(CharacterCreationMagicResonanceFinalizationRules.TryProjectOption(manabolt, 1, out var spellSource));
            Assert.IsNotNull(spellSource);
            Assert.IsTrue(fixtureContext.TryResolveCreationSkillsCatalog(out var skills));
            var spellcasting = skills!.ActiveSkills.Single(row => row.Name == "Spellcasting");
            f.Edit(root =>
            {
                int order = 0;
                CharacterCreationAwakenedLegacyProjector.ApplyOptions(root, "spells", "spell", [spellSource],
                    [manabolt.Identity], magicAuthority.AuthorityDigest, [], ref order);
                root.Add(new XElement("newskills", new XElement("skills",
                    CharacterCreationPurchasedSkillsLegacyProjector.BuildSkill(spellcasting,
                        new(spellcasting.SourceSkillId, spellcasting.Kind, KarmaLevels: 1), Guid.NewGuid(), Guid.Empty)),
                    new XElement("knoskills"), new XElement("groups")));
            });
        }
        var firstSelection = stockMetamagic == StockQuickening
            ? new CharacterCareerInitiationSelection(StockQuickening, AcceptObligations: true) { ArtSourceId = StockQuickeningArt }
            : BenefitSelection(stockMetamagic ?? Centering);
        var firstQuote = f.Read(firstSelection);
        Assert.IsTrue(firstQuote.CanApply, string.Join(";", firstQuote.Blockers));
        if (stockMetamagic is not null)
        {
            Assert.AreEqual(0, firstQuote.CurrentGrade);
            Assert.AreEqual(1, firstQuote.NextGrade);
            Assert.AreEqual(13, firstQuote.KarmaCost);
        }
        var first = new CharacterCareerInitiationPlan(Guid.NewGuid(), firstQuote, Date);
        var firstResult = f.Service.Commit(f.Owners.Capture(), first);
        Assert.AreEqual(CharacterCareerInitiationOutcome.Applied, firstResult.Outcome, firstResult.Error);

        var queries = new XmlCharacterFileQueries(new CharacterFileService());
        // The receiving client validates the full document before opening the retained overview.
        var validation = queries.Validate(new(f.Saved().Document.Content));
        Assert.IsTrue(validation.IsValid, string.Join("; ", validation.Issues.Select(issue => issue.Code + " " + issue.Path)));
        var sources = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(f.Root, f.Root, null));
        var producer = FileWorkspaceStore.CreateWithRetainedRuleSources(f.StorePath, queries);
        var bridge = new WorkspaceRoamingRuleEnvironmentBridge(producer, f.Owners, sources, queries);
        using var exported = bridge.Export(f.Owners.Capture(), f.Id);
        string destination = Path.Combine(directory, "store");
        var imported = FileWorkspaceStore.CreateWithRetainedRuleSources(destination, queries);
        var restore = new WorkspacePrivateRuleSourceClosureRestoreService(imported, f.Owners, queries);
        using var review = restore.ReviewWithPreview(f.Owners.Capture(), exported.Bytes, exported.Snapshot.RuleEnvironment.Binding);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome,
            string.Join(";", review.Result.Blockers ?? []));
        if (savedSpellFault is not null)
        {
            // Prove the same real producer, owner and retained rules admit the ordinary row first.
            Assert.IsTrue(learnManaboltForCasting);
            // Keep the producer's original formatting. Fixture.Edit reparses the entire
            // character without whitespace and changes bytes unrelated to this fault.
            var original = f.Saved();
            string originalCharacter = original.Document.Content;
            var root = XElement.Parse(originalCharacter, LoadOptions.PreserveWhitespace);
            Assert.AreEqual(originalCharacter, root.ToString(SaveOptions.DisableFormatting));
            var spell = root.Element("spells")!.Elements("spell").Single();
            Assert.AreEqual("Manabolt", spell.Element("name")!.Value);
            Assert.IsNotNull(spell.Element("descriptors"));
            Assert.IsNull(spell.Element("descriptor"));
            switch (savedSpellFault)
            {
                case "descriptor-alias": spell.Add(new XElement("descriptor", spell.Element("descriptors")!.Value)); break;
                case "drain-value":
                    Assert.AreEqual("F-3", spell.Element("dv")!.Value);
                    spell.SetElementValue("dv", "F-2");
                    break;
                case "positive-grade": spell.SetElementValue("grade", 1); break;
                case "custom-extended": spell.SetElementValue("customextended", true); break;
                default: Assert.Fail("Unknown saved spell fault: " + savedSpellFault); break;
            }
            Assert.IsTrue(f.Store.ReplaceWorkspaceDocument(f.Id, original.ContentRevision,
                original.Document with { State = original.Document.State with
                    { Payload = root.ToString(SaveOptions.DisableFormatting) } }).Success);
            Assert.IsTrue(f.Store.SaveCheckpoint(f.Id, original.ContentRevision + 1).Success);
            string changedCharacter = f.Saved().Document.Content;
            Assert.AreNotEqual(originalCharacter, changedCharacter);
            using var changedExport = bridge.Export(f.Owners.Capture(), f.Id);
            var receiverFiles = SnapshotGradeFiles(directory);
            var producerFiles = SnapshotGradeFiles(f.StorePath);
            using var refused = restore.ReviewWithPreview(f.Owners.Capture(), changedExport.Bytes,
                changedExport.Snapshot.RuleEnvironment.Binding);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Rejected, refused.Result.Outcome,
                string.Join(";", refused.Result.Blockers ?? []));
            CollectionAssert.AreEqual(new[] { "current-rule-environment-canonical-consumption-unavailable" },
                (refused.Result.Blockers ?? []).ToArray());
            Assert.AreEqual(Guid.Empty, refused.OperationId);
            Assert.IsNull(refused.AdmissionDigest);
            Assert.IsNotNull(refused.PreviewCurrentEnvironment);
            Assert.IsNotNull(refused.PreviewContinuation);
            Assert.AreEqual(changedCharacter, refused.PreviewContinuation.Snapshot.Workspace.Document.Content);
            AssertGradeFiles(receiverFiles, directory);
            AssertGradeFiles(producerFiles, f.StorePath);

            // A saved edit/revision must not itself explain the canonical refusal.
            var changed = f.Saved();
            Assert.IsTrue(f.Store.ReplaceWorkspaceDocument(f.Id, changed.ContentRevision, original.Document).Success);
            Assert.IsTrue(f.Store.SaveCheckpoint(f.Id, changed.ContentRevision + 1).Success);
            Assert.AreEqual(originalCharacter, f.Saved().Document.Content);
            using var restoredExport = bridge.Export(f.Owners.Capture(), f.Id);
            var restoredProducerFiles = SnapshotGradeFiles(f.StorePath);
            using var restoredReview = restore.ReviewWithPreview(f.Owners.Capture(), restoredExport.Bytes,
                restoredExport.Snapshot.RuleEnvironment.Binding);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, restoredReview.Result.Outcome,
                string.Join(";", restoredReview.Result.Blockers ?? []));
            AssertGradeFiles(receiverFiles, directory);
            AssertGradeFiles(restoredProducerFiles, f.StorePath);
            return;
        }
        var result = restore.ConfirmPortableReview(review, true);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, result.Outcome, string.Join(";", result.Blockers ?? []));
        Directory.Delete(Path.Combine(f.Root, "Chummer"), true);
        var saved = imported.WithCurrentRuleEnvironment(f.Owners, f.Owners.Capture(), f.Id, (current, _) => current);
        Assert.AreEqual(f.Saved().Document.Content, saved.Document.Content);
        var binding = ReadGradeEnvironment(destination, f.Id);
        Assert.IsNotNull(binding);
        Assert.AreEqual(exported.Snapshot.RuleEnvironment.Binding.WorkspaceId, binding.WorkspaceId);
        Assert.IsFalse(string.IsNullOrWhiteSpace(binding.ExecutionProfile));
        var archives = SnapshotGradeFiles(destination).Where(row => row.Value == binding.CaptureDigest.Replace("sha256:", ""))
            .ToDictionary(row => row.Key, row => row.Value);
        Assert.AreEqual(1, archives.Count, "The current imported archive must be durably present.");
        File.WriteAllBytes(Path.Combine(directory, "imported.closure"), exported.Bytes);
        Assert.IsNotNull(firstResult.Entry);
        var fixture = new PersistedGradeEnvironmentFixture(Environment.ProcessId, f.Id, firstResult.Entry.BenefitId,
            Path.Combine(f.Root, "Chummer"), first, saved.Document.Content, binding, archives);
        File.WriteAllText(Path.Combine(directory, "fixture.json"), JsonSerializer.Serialize(fixture));
    }

    internal static void AdvancePersistedGradeEnvironment(string directory, bool requireSeparateProcess = false)
    {
        var fixture = LoadGradeFixture(directory);
        if (requireSeparateProcess) Assert.AreNotEqual(fixture.ImportProcess, Environment.ProcessId);
        Assert.IsFalse(Directory.Exists(fixture.RemovedSources));
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var ambient = new NoAmbientGradeSources();
        string path = Path.Combine(directory, "store");
        var store = OpenGradeStore(path);
        var service = new OwnerBoundCharacterCareerInitiationService(store, owners, new CharacterCareerInitiationAuthorityResolver(ambient));
        var before = store.WithCurrentRuleEnvironment(owners, owners.Capture(), fixture.Workspace, (current, _) => current);
        Assert.AreEqual(fixture.Character, before.Document.Content);
        var snapshot = SnapshotGradeFiles(path);
        var quote = service.Read(owners.Capture(), fixture.Workspace, BenefitSelection(Masking));
        Assert.IsNotNull(quote);
        Assert.IsTrue(quote.CanApply, string.Join(";", quote.Blockers));
        Assert.AreEqual(1, quote.CurrentGrade);
        Assert.AreEqual(2, quote.NextGrade);
        Assert.AreEqual(16, quote.KarmaCost);
        var recompiled = quote.RecompiledMetamagics!.Single();
        Assert.AreEqual(fixture.EffectOwner, recompiled.InstanceId);
        Assert.AreEqual(Centering, recompiled.SourceId);
        Assert.AreEqual("1", XElement.Parse(recompiled.EffectsBefore.Single()).Element("val")!.Value);
        Assert.AreEqual("2", XElement.Parse(recompiled.EffectsAfter.Single()).Element("val")!.Value);
        AssertGradeFiles(snapshot, path); // Preview/cancel is read-only.
        var plan = new CharacterCareerInitiationPlan(Guid.NewGuid(), quote, Date);
        AssertBadGradeBinding(directory, "missing", owners, fixture, plan);
        AssertBadGradeBinding(directory, "foreign", owners, fixture, plan);
        AssertGradeFiles(snapshot, path);
        var result = service.Commit(owners.Capture(), plan);
        Assert.AreEqual(CharacterCareerInitiationOutcome.Applied, result.Outcome, result.Error);
        var after = store.WithCurrentRuleEnvironment(owners, owners.Capture(), fixture.Workspace, (current, _) => current);
        var root = XElement.Parse(after.Document.Content);
        Assert.AreEqual("2", root.Element("initiategrade")!.Value);
        Assert.AreEqual("71", root.Element("karma")!.Value);
        Assert.AreEqual(2, root.Element("expenses")!.Elements().Count());
        Assert.AreEqual(XElement.Parse(fixture.Character).Element("metamagics")!.Elements().Single().ToString(SaveOptions.DisableFormatting),
            root.Element("metamagics")!.Elements().Single(x => x.Element("guid")!.Value == fixture.EffectOwner.ToString("D")).ToString(SaveOptions.DisableFormatting));
        var originalMetadata = XElement.Parse(fixture.Character);
        var currentMetadata = new XElement(root);
        foreach (string field in new[] { "karma", "arts", "initiategrade", "initiationgrades", "metamagics", "improvements", "expenses" })
        { originalMetadata.Element(field)?.Remove(); currentMetadata.Element(field)?.Remove(); }
        Assert.IsTrue(XNode.DeepEquals(originalMetadata, currentMetadata), "Unrelated metadata must survive import and grade purchase.");
        Assert.IsTrue(CharacterCareerInitiationTransaction.ObserveHistory(after));
        var binding = ReadGradeEnvironment(path, fixture.Workspace);
        Assert.AreNotEqual(fixture.Binding.CaptureDigest, binding.CaptureDigest, "The store must recapture the changed character itself.");
        Assert.AreEqual(fixture.Binding.RequiredPackageSetDigest, binding.RequiredPackageSetDigest);
        Assert.AreEqual(JsonSerializer.Serialize(fixture.Binding.OrderedCustomSources), JsonSerializer.Serialize(binding.OrderedCustomSources));
        Assert.AreEqual(fixture.Binding.ChosenRuleProfileId, binding.ChosenRuleProfileId);
        foreach (var archive in fixture.Archives) Assert.AreEqual(archive.Value, GradeFileHash(Path.Combine(path, archive.Key)));
        Assert.AreEqual(0, ambient.Reads, "The subject must never fall back to installation sources.");
        File.WriteAllText(Path.Combine(directory, "fixture.json"), JsonSerializer.Serialize(fixture with
        { AdvanceProcess = Environment.ProcessId, Second = plan, AfterCharacter = after.Document.Content, AfterAuxiliaryDigest = after.Document.AuxiliaryStateDigest }));
        File.WriteAllText(Path.Combine(directory, "quote.json"), JsonSerializer.Serialize(quote));
    }

    internal static void ReopenPersistedGradeEnvironment(string directory, bool requireSeparateProcess = false)
    {
        var fixture = LoadGradeFixture(directory);
        if (requireSeparateProcess)
        {
            Assert.AreNotEqual(fixture.ImportProcess, Environment.ProcessId);
            Assert.AreNotEqual(fixture.AdvanceProcess, Environment.ProcessId);
        }
        Assert.IsFalse(Directory.Exists(fixture.RemovedSources));
        string path = Path.Combine(directory, "store");
        var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
        var ambient = new NoAmbientGradeSources();
        var store = OpenGradeStore(path);
        var before = SnapshotGradeFiles(path);
        var service = new OwnerBoundCharacterCareerInitiationService(store, owners, new CharacterCareerInitiationAuthorityResolver(ambient));
        var reader = new OwnerBoundCharacterCareerMagicReader(store, owners, ambient,
            new OwnerBoundCharacterCareerPowerService(store, owners, new OwnerManagedCareerPowerAuthorityResolver(ambient)));
        // The first Magic read after reopening needs neither a quote nor a replay.
        var magic = reader.Read(owners.Capture(), fixture.Workspace);
        Assert.IsNotNull(magic);
        Assert.IsTrue(magic.Applicable && magic.AllowsOwnerManagedTransactions);
        Assert.AreEqual(0, magic.Blockers.Count, string.Join(";", magic.Blockers));
        Assert.IsNotNull(magic.OwnedMetamagics);
        Assert.AreEqual(2, magic.OwnedMetamagics.Count);
        var owned = magic.OwnedMetamagics.Single(row => row.InstanceId == fixture.EffectOwner);
        Assert.AreEqual(Centering, owned.SourceId);
        var instance = XElement.Parse(owned.InstanceXml);
        Assert.AreEqual(fixture.EffectOwner.ToString("D"), instance.Element("guid")!.Value);
        Assert.AreEqual("1", instance.Element("grade")!.Value);
        Assert.AreEqual("Centering (grade-effects fixture)", instance.Element("name")!.Value);
        Assert.AreEqual(XElement.Parse(fixture.Character).Element("metamagics")!.Elements().Single()
            .ToString(SaveOptions.DisableFormatting), owned.InstanceXml);
        CollectionAssert.AreEqual(owned.EffectsBefore.ToArray(), owned.EffectsAfter.ToArray());
        var visibleEffect = XElement.Parse(owned.EffectsAfter.Single());
        Assert.AreEqual(fixture.EffectOwner.ToString("D"), visibleEffect.Element("sourcename")!.Value);
        Assert.AreEqual("Metamagic", visibleEffect.Element("improvementsource")!.Value);
        Assert.AreEqual("Skill", visibleEffect.Element("improvementttype")!.Value);
        Assert.AreEqual("Perception", visibleEffect.Element("improvedname")!.Value);
        Assert.AreEqual("2", visibleEffect.Element("val")!.Value);
        Assert.AreEqual("0", visibleEffect.Element("addtorating")!.Value);
        Assert.AreEqual(JsonSerializer.Serialize(magic), JsonSerializer.Serialize(reader.Read(owners.Capture(), fixture.Workspace)));
        AssertGradeFiles(before, path);
        // A portable import preserves historical receipts without making them
        // locally replayable. Only the post-import purchase can replay here.
        Assert.AreEqual(CharacterCareerInitiationOutcome.IdempotencyConflict, service.Commit(owners.Capture(), fixture.First).Outcome);
        Assert.AreEqual(CharacterCareerInitiationOutcome.Replayed, service.Commit(owners.Capture(), fixture.Second!).Outcome);
        // This public store lookup supplies the retained resolver. The test never
        // restores an archive or creates an overlay resolver for the subject.
        var visible = store.WithCurrentRuleEnvironment(owners, owners.Capture(), fixture.Workspace, (saved, retained) =>
        {
            Assert.AreEqual(fixture.AfterCharacter, saved.Document.Content);
            Assert.AreEqual(fixture.AfterAuxiliaryDigest, saved.Document.AuxiliaryStateDigest);
            Assert.AreEqual(CharacterCareerMagicReadBinding.Create(owners.Capture(), saved), magic.Binding);
            Assert.IsFalse(saved.CanReplayReceipt(fixture.First.TargetWorkspaceRevision));
            Assert.IsTrue(saved.CanReplayReceipt(fixture.Second!.TargetWorkspaceRevision));
            Assert.IsTrue(CharacterCareerInitiationRules.Same(fixture.First,
                saved.Document.AuxiliaryState.CharacterCareerInitiationTransactions!.Single(x => x.Plan.TransactionId == fixture.First.TransactionId).Plan));
            var context = retained.TryCreateContext(saved.Document.Content)!;
            Assert.IsTrue(((ICharacterCareerInitiationSourceContext)context).TryResolveCareerInitiationSources(out var sources));
            var root = XElement.Parse(saved.Document.Content);
            var settings = CharacterCareerInitiationProjection.Parse(sources!.SettingsXml, "settings");
            var grades = CharacterCareerInitiationProjection.ReadCurrentGrades5719(root, settings, context);
            Assert.AreEqual(2, grades.Grade);
            // A retained quote also binds its current Essence/owner proof. Its
            // composite authority digest is not the catalog-only read digest.
            Assert.AreEqual(CharacterCareerInitiationRules.Digest(sources), grades.SourceDigest);
            var effectOwner = grades.Owners.Single(x => x.Id == fixture.EffectOwner);
            Assert.AreEqual(Centering, effectOwner.SourceId);
            var reviewed = fixture.Second!.Quote.RecompiledMetamagics!.Single();
            Assert.AreEqual(reviewed.SourceXml, effectOwner.SourceXml);
            CollectionAssert.AreEqual(reviewed.EffectsAfter.ToArray(), effectOwner.Effects.ToArray());
            Assert.AreEqual(effectOwner.SourceXml, owned.SourceXml);
            Assert.AreEqual(effectOwner.SavedXml, owned.InstanceXml);
            CollectionAssert.AreEqual(effectOwner.Effects.ToArray(), owned.EffectsAfter.ToArray());
            Assert.AreEqual("1", XElement.Parse(effectOwner.SavedXml).Element("grade")!.Value);
            string name = XElement.Parse(effectOwner.SourceXml).Element("name")!.Value;
            Assert.AreEqual("Centering (grade-effects fixture)", name);
            var effect = XElement.Parse(effectOwner.Effects.Single());
            Assert.AreEqual("Skill", effect.Element("improvementttype")!.Value);
            Assert.AreEqual("Perception", effect.Element("improvedname")!.Value);
            Assert.AreEqual("2", effect.Element("val")!.Value);
            Assert.AreEqual("0", effect.Element("addtorating")!.Value);
            var staleEffects = new XElement(root);
            CharacterCareerInitiationProjection.OwnedEffects(staleEffects, fixture.EffectOwner).Single().SetElementValue("val", 1);
            Assert.ThrowsExactly<InvalidDataException>(() => CharacterCareerInitiationProjection.ReadCurrentGrades5719(staleEffects, settings, context));
            // Removing the early guard must not admit a forged Art source.
            var forged = new XElement(root);
            forged.Element("arts")!.Elements().First().SetElementValue("sourceid", Guid.NewGuid());
            Assert.ThrowsExactly<InvalidDataException>(() => CharacterCareerInitiationProjection.ReadCurrentGrades5719(forged, settings, context));
            Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var authority));
            Assert.ThrowsExactly<InvalidDataException>(() => CharacterCreationNativeMagic1430.EvaluateCurrent(root,
                authority.MysticAdeptPowerPointPolicy, root.Element("settings")!.Value, "Priority"));
            return new { Source = name, SourceId = effectOwner.SourceId, Owner = effectOwner.Id, Target = "Perception", Modifier = 2, AcquisitionGrade = 1 };
        });
        Assert.AreEqual(0, ambient.Reads);
        AssertGradeFiles(before, path);
        foreach (var archive in fixture.Archives) Assert.AreEqual(archive.Value, GradeFileHash(Path.Combine(path, archive.Key)));
        foreach (string fault in new[] { "missing", "foreign", "stale", "owner", "digest", "source", "source-missing" })
            AssertBadGradeBinding(directory, fault, owners, fixture, null);
        var staleOwner = owners.Capture();
        owners.Set(new OwnerScope("foreign-magic-reader"));
        Assert.IsNull(reader.Read(staleOwner, fixture.Workspace));
        Assert.IsNull(reader.Read(owners.Capture(), fixture.Workspace));
        owners.Set(OwnerScope.LocalSingleUser);
        Assert.IsNull(reader.Read(staleOwner, fixture.Workspace), "Returning to an owner must not revive an old read stamp.");
        Assert.AreEqual(0, ambient.Reads);
        AssertGradeFiles(before, path);
        File.WriteAllText(Path.Combine(directory, "visible.json"), JsonSerializer.Serialize(visible));
    }

    private static void AssertBadGradeBinding(string directory, string fault,
        CharacterCreationAttributesServiceTests.AllocationOwners owners, PersistedGradeEnvironmentFixture fixture,
        CharacterCareerInitiationPlan? plan)
    {
        string copy = Path.Combine(directory, fault);
        string original = Path.Combine(directory, "store");
        foreach (string file in Directory.EnumerateFiles(original, "*", SearchOption.AllDirectories))
        {
            string destination = Path.Combine(copy, Path.GetRelativePath(original, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
        try
        {
            var store = OpenGradeStore(copy);
            string record = GradeRecordPath(copy, fixture.Workspace);
            var json = JsonNode.Parse(File.ReadAllText(record))!;
            var environment = json["RetainedRuleSources"]!["CurrentEnvironment"]!;
            switch (fault)
            {
                case "missing": json["RetainedRuleSources"]!["CurrentEnvironment"] = null; break;
                case "foreign": environment["WorkspaceId"] = JsonSerializer.SerializeToNode(new CharacterWorkspaceId("foreign-grade-runner")); break;
                case "stale": environment["ContentRevision"] = environment["ContentRevision"]!.GetValue<long>() - 1; break;
                case "owner": environment["OwnerId"] = "foreign-grade-owner"; break;
                case "digest": environment["CharacterDigest"] = fixture.Binding.CharacterDigest; break;
                case "source":
                case "source-missing":
                    string captureDigest = ReadGradeEnvironment(copy, fixture.Workspace).CaptureDigest.Replace("sha256:", "");
                    string archive = Path.Combine(copy, SnapshotGradeFiles(copy).Single(row => row.Value == captureDigest).Key);
                    if (fault == "source-missing") File.Delete(archive);
                    else
                    {
                        byte[] bytes = File.ReadAllBytes(archive);
                        bytes[^1] ^= 1;
                        File.WriteAllBytes(archive, bytes);
                    }
                    break;
                default: Assert.Fail("Unknown grade binding fault: " + fault); break;
            }
            File.WriteAllText(record, json.ToJsonString());
            var before = SnapshotGradeFiles(copy);
            var ambient = new NoAmbientGradeSources();
            var reader = new OwnerBoundCharacterCareerMagicReader(store, owners, ambient,
                new OwnerBoundCharacterCareerPowerService(store, owners, new OwnerManagedCareerPowerAuthorityResolver(ambient)));
            Assert.IsNull(reader.Read(owners.Capture(), fixture.Workspace), fault);
            if (plan is not null)
            {
                var service = new OwnerBoundCharacterCareerInitiationService(store, owners, new CharacterCareerInitiationAuthorityResolver(ambient));
                Assert.IsNull(service.Read(owners.Capture(), fixture.Workspace, BenefitSelection(Masking)));
                var result = service.Commit(owners.Capture(), plan);
                Assert.IsFalse(result.Outcome is CharacterCareerInitiationOutcome.Applied or CharacterCareerInitiationOutcome.Replayed);
            }
            Assert.AreEqual(0, ambient.Reads);
            AssertGradeFiles(before, copy);
        }
        finally { Directory.Delete(copy, true); }
    }

    private static FileWorkspaceStore OpenGradeStore(string path)
        => FileWorkspaceStore.CreateWithRetainedRuleSources(path, new XmlCharacterFileQueries(new CharacterFileService()));
    private static string GradeRecordPath(string path, CharacterWorkspaceId id)
        => Directory.EnumerateFiles(path, id.Value + ".json", SearchOption.AllDirectories).Single();
    private static WorkspaceCurrentRuleEnvironmentBinding ReadGradeEnvironment(string path, CharacterWorkspaceId id)
        => JsonNode.Parse(File.ReadAllText(GradeRecordPath(path, id)))!["RetainedRuleSources"]!["CurrentEnvironment"]!
            .Deserialize<WorkspaceCurrentRuleEnvironmentBinding>()!;
    private static string GradeFileHash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
    private static Dictionary<string, string> SnapshotGradeFiles(string path)
        => Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .ToDictionary(file => Path.GetRelativePath(path, file), GradeFileHash);
    private static void AssertGradeFiles(Dictionary<string, string> before, string path)
        => Assert.AreEqual(JsonSerializer.Serialize(before), JsonSerializer.Serialize(SnapshotGradeFiles(path)), "Saved files changed during a read or refused operation.");
    private static PersistedGradeEnvironmentFixture LoadGradeFixture(string directory)
        => JsonSerializer.Deserialize<PersistedGradeEnvironmentFixture>(File.ReadAllText(Path.Combine(directory, "fixture.json")))!;
    private sealed record PersistedGradeEnvironmentFixture(int ImportProcess, CharacterWorkspaceId Workspace, Guid EffectOwner,
        string RemovedSources, CharacterCareerInitiationPlan First, string Character, WorkspaceCurrentRuleEnvironmentBinding Binding,
        Dictionary<string, string> Archives, int AdvanceProcess = 0, CharacterCareerInitiationPlan? Second = null,
        string? AfterCharacter = null, string? AfterAuxiliaryDigest = null);
    private sealed class NoAmbientGradeSources : ICharacterSourceDataResolver
    {
        public int Reads { get; private set; }
        public ICharacterSourceDataContext? TryCreateContext(string characterXml)
        { Reads++; throw new InvalidOperationException("Ambient source lookup is forbidden in this fixture."); }
    }
    private sealed class GradeEnvironmentFault(Action<FileWorkspaceStoreFaultStage, string, string> action) : IFileWorkspaceStoreFaultInjector
    {
        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
            => action(stage, targetPath, tempPath);
    }
}
