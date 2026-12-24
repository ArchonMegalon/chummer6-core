using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Chummer.Application.Characters;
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
    {
        string directory = Path.Combine(Path.GetTempPath(), "chummer-persisted-stock-quickening-" + Guid.NewGuid().ToString("N"));
        try
        {
            PreparePersistedGradeEnvironmentCore(directory, stockQuickening: true);
            var fixture = LoadGradeFixture(directory);
            Assert.IsFalse(Directory.Exists(fixture.RemovedSources));
            Assert.IsFalse(fixture.Binding.OrderedCustomSources.Any(), "The stock case must not enable house-rule sources.");
            var owners = new CharacterCreationAttributesServiceTests.AllocationOwners();
            var ambient = new NoAmbientGradeSources();
            string path = Path.Combine(directory, "store");
            var store = OpenGradeStore(path);
            var before = store.WithCurrentRuleEnvironment(owners, owners.Capture(), fixture.Workspace, (current, _) => current);
            var original = XElement.Parse(before.Document.Content, LoadOptions.PreserveWhitespace);
            var instance = original.Element("metamagics")!.Elements("metamagic").Single();
            Assert.AreEqual(StockQuickening.ToString("D"), instance.Element("sourceid")!.Value);
            Assert.AreEqual(fixture.EffectOwner.ToString("D"), instance.Element("guid")!.Value);
            Assert.AreEqual("1", instance.Element("grade")!.Value);
            Assert.AreEqual(StockQuickeningArt.ToString("D"), original.Element("arts")!.Elements("art").Single().Element("sourceid")!.Value);
            string instanceXml = instance.ToString(SaveOptions.DisableFormatting);
            var flag = original.Element("improvements")!.Elements("improvement").Single(x =>
                x.Element("improvementttype")!.Value == "QuickeningMetamagic");
            Assert.AreEqual(fixture.EffectOwner.ToString("D"), flag.Element("sourcename")!.Value);
            Assert.AreEqual("Metamagic", flag.Element("improvementsource")!.Value);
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
            AssertGradeFiles(files, path);
            var plan = new CharacterCareerInitiationPlan(Guid.NewGuid(), quote, Date);
            var result = service.Commit(owners.Capture(), plan);
            Assert.AreEqual(CharacterCareerInitiationOutcome.Applied, result.Outcome, result.Error);
            var after = store.WithCurrentRuleEnvironment(owners, owners.Capture(), fixture.Workspace, (current, _) => current);
            var advanced = XElement.Parse(after.Document.Content, LoadOptions.PreserveWhitespace);
            Assert.AreEqual("2", advanced.Element("initiategrade")!.Value);
            Assert.AreEqual("71", advanced.Element("karma")!.Value);
            Assert.AreEqual(2, advanced.Element("expenses")!.Elements().Count());
            Assert.AreEqual(2, advanced.Element("metamagics")!.Elements("metamagic").Count());
            Assert.AreEqual(instanceXml, advanced.Element("metamagics")!.Elements("metamagic")
                .Single(x => x.Element("guid")!.Value == fixture.EffectOwner.ToString("D")).ToString(SaveOptions.DisableFormatting));
            Assert.AreEqual(flagXml, advanced.Element("improvements")!.Elements("improvement")
                .Single(x => x.Element("improvementttype")!.Value == "QuickeningMetamagic").ToString(SaveOptions.DisableFormatting));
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
            Assert.AreEqual(StockQuickening, owned.SourceId);
            Assert.AreEqual(instanceXml, owned.InstanceXml);
            var source = XElement.Parse(owned.SourceXml);
            Assert.AreEqual(StockQuickening.ToString("D"), source.Element("id")!.Value);
            Assert.AreEqual("Quickening", source.Element("name")!.Value);
            Assert.AreEqual("SR5", source.Element("source")!.Value);
            Assert.IsTrue(XNode.DeepEquals(new XElement("bonus", new XElement("quickeningmetamagic")), source.Element("bonus")));
            Assert.AreEqual(flagXml, owned.EffectsBefore.Single());
            CollectionAssert.AreEqual(owned.EffectsBefore.ToArray(), owned.EffectsAfter.ToArray());
            Assert.AreEqual(1, magic.OwnedMetamagics.SelectMany(row => row.EffectsAfter)
                .Count(effect => XElement.Parse(effect).Element("improvementttype")!.Value == "QuickeningMetamagic"));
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
            Assert.AreEqual(0, coldAmbient.Reads);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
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
        => PreparePersistedGradeEnvironmentCore(directory, stockQuickening: false);

    private static void PreparePersistedGradeEnvironmentCore(string directory, bool stockQuickening)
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
        const string custom = "GradeEffectsFixture";
        if (!stockQuickening)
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
            if (!stockQuickening)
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
        var firstSelection = stockQuickening
            ? new CharacterCareerInitiationSelection(StockQuickening, AcceptObligations: true) { ArtSourceId = StockQuickeningArt }
            : BenefitSelection(Centering);
        var firstQuote = f.Read(firstSelection);
        Assert.IsTrue(firstQuote.CanApply, string.Join(";", firstQuote.Blockers));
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
