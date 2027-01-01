#nullable enable annotations

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Xml.Linq;
using Chummer.Contracts.Api;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Presentation;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Infrastructure.Workspaces;
using Chummer.Rulesets.Sr4;
using Chummer.Rulesets.Sr5;
using Chummer.Rulesets.Sr6;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public partial class WorkspaceServiceTests
{
    [TestMethod]
    public void UpdateWorkspaceMetadata_preserves_legacy_json_shape_until_long_notes_are_supplied()
    {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web);

        string legacyJson = JsonSerializer.Serialize(
            new UpdateWorkspaceMetadata("Name", "Alias", "Notes"),
            options);
        string longNotesJson = JsonSerializer.Serialize(
            new UpdateWorkspaceMetadata("Name", "Alias", "Notes")
            {
                GameNotes = "Game",
                GroupNotes = "Group"
            },
            options);

        Assert.IsFalse(legacyJson.Contains("gameNotes", StringComparison.Ordinal));
        Assert.IsFalse(legacyJson.Contains("groupNotes", StringComparison.Ordinal));
        StringAssert.Contains(longNotesJson, "\"gameNotes\":\"Game\"");
        StringAssert.Contains(longNotesJson, "\"groupNotes\":\"Group\"");
    }

    [TestMethod]
    public void Import_does_not_create_workspace_when_summary_parse_fails()
    {
        TrackingWorkspaceStore store = new();
        WorkspaceService workspaceService = CreateWorkspaceService(
            store,
            new ThrowingCharacterFileQueries(),
            new NoopCharacterSectionQueries(),
            new NoopCharacterMetadataCommands());

        Assert.ThrowsExactly<FormatException>(() => workspaceService.Import(new WorkspaceImportDocument(
            "<character><name>Broken</name></character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml)));
        Assert.AreEqual(0, store.CreateCallCount);
    }

    [TestMethod]
    public void Import_with_owner_scope_routes_create_through_owner_scoped_store()
    {
        TrackingWorkspaceStore store = new();
        WorkspaceService workspaceService = CreateWorkspaceService(
            store,
            new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlCharacterSectionQueries(new CharacterSectionService()),
            new XmlCharacterMetadataCommands(new CharacterFileService()));

        WorkspaceImportResult imported = workspaceService.Import(
            new OwnerScope("Alice@example.com"),
            new WorkspaceImportDocument(
                "<character><name>Scoped</name><alias>Owner</alias><metatype>Human</metatype><buildmethod>Priority</buildmethod><createdversion>1.0</createdversion><appversion>1.0</appversion><karma>0</karma><nuyen>0</nuyen><created>True</created></character>",
                RulesetDefaults.Sr5,
                WorkspaceDocumentFormat.NativeXml));

        Assert.IsFalse(string.IsNullOrWhiteSpace(imported.Id.Value));
        Assert.AreEqual("alice@example.com", store.LastCreateOwner?.NormalizedValue);
    }

    [TestMethod]
    public void Import_with_local_single_user_scope_routes_through_the_unscoped_store_lane()
    {
        TrackingWorkspaceStore store = new();
        WorkspaceService workspaceService = CreateWorkspaceService(
            store,
            new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlCharacterSectionQueries(new CharacterSectionService()),
            new XmlCharacterMetadataCommands(new CharacterFileService()));

        WorkspaceImportResult imported = workspaceService.Import(
            OwnerScope.LocalSingleUser,
            CreateScopedImportDocument("Local"));

        Assert.IsFalse(string.IsNullOrWhiteSpace(imported.Id.Value));
        Assert.IsNull(store.LastCreateOwner);
        CollectionAssert.Contains(
            workspaceService.List(OwnerScope.LocalSingleUser).Select(static workspace => workspace.Id.Value).ToArray(),
            imported.Id.Value);
        Assert.HasCount(0, workspaceService.List(new OwnerScope("alice@example.com")));
    }

    [TestMethod]
    public void Import_with_blank_owner_scope_remains_rejected()
    {
        WorkspaceService workspaceService = CreateWorkspaceService(
            new InMemoryWorkspaceStore(),
            new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlCharacterSectionQueries(new CharacterSectionService()),
            new XmlCharacterMetadataCommands(new CharacterFileService()));

        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
            workspaceService.Import(new OwnerScope("  "), CreateScopedImportDocument("Blank")));

        Assert.AreEqual("Owner scope is invalid.", failure.Message);
        Assert.HasCount(0, workspaceService.List());
    }

    [TestMethod]
    public void Raw_local_single_user_owner_value_cannot_enter_the_trusted_local_lane()
    {
        WorkspaceService workspaceService = CreateWorkspaceService(
            new InMemoryWorkspaceStore(),
            new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlCharacterSectionQueries(new CharacterSectionService()),
            new XmlCharacterMetadataCommands(new CharacterFileService()));
        OwnerScope suppliedOwner = new(" LOCAL-SINGLE-USER ");
        OwnerScope deserializedOwner = JsonSerializer.Deserialize<OwnerScope>(
            "{\"Value\":\"local-single-user\"}");
        WorkspaceImportResult localImport = workspaceService.Import(
            OwnerScope.LocalSingleUser,
            CreateScopedImportDocument("Local"));

        Assert.IsTrue(OwnerScope.LocalSingleUser.IsLocalSingleUser);
        Assert.IsTrue(suppliedOwner.UsesLocalSingleUserValue);
        Assert.IsFalse(suppliedOwner.IsLocalSingleUser);
        Assert.IsTrue(deserializedOwner.UsesLocalSingleUserValue);
        Assert.IsFalse(deserializedOwner.IsLocalSingleUser);
        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
            workspaceService.Import(suppliedOwner, CreateScopedImportDocument("Untrusted")));

        Assert.AreEqual("Owner scope is invalid.", failure.Message);
        CollectionAssert.AreEqual(
            new[] { localImport.Id.Value },
            workspaceService.List(OwnerScope.LocalSingleUser)
                .Select(static workspace => workspace.Id.Value)
                .ToArray());
        Assert.HasCount(0, workspaceService.List(suppliedOwner));
    }

    [TestMethod]
    public void Import_with_named_owner_scopes_keeps_two_owner_and_local_lanes_isolated()
    {
        WorkspaceService workspaceService = CreateWorkspaceService(
            new InMemoryWorkspaceStore(),
            new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlCharacterSectionQueries(new CharacterSectionService()),
            new XmlCharacterMetadataCommands(new CharacterFileService()));
        OwnerScope alice = new("Alice@example.com");
        OwnerScope bob = new("Bob@example.com");

        WorkspaceImportResult aliceImport = workspaceService.Import(alice, CreateScopedImportDocument("Alice"));
        WorkspaceImportResult bobImport = workspaceService.Import(bob, CreateScopedImportDocument("Bob"));

        CollectionAssert.AreEqual(
            new[] { aliceImport.Id.Value },
            workspaceService.List(alice).Select(static workspace => workspace.Id.Value).ToArray());
        CollectionAssert.AreEqual(
            new[] { bobImport.Id.Value },
            workspaceService.List(bob).Select(static workspace => workspace.Id.Value).ToArray());
        Assert.HasCount(0, workspaceService.List(OwnerScope.LocalSingleUser));
    }

    private static WorkspaceImportDocument CreateScopedImportDocument(string name)
        => new(
            $"<character><name>{name}</name><alias>Owner</alias><metatype>Human</metatype><buildmethod>Priority</buildmethod><createdversion>1.0</createdversion><appversion>1.0</appversion><karma>0</karma><nuyen>0</nuyen><created>True</created></character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml);

    [TestMethod]
    public void GetOverview_reads_one_immutable_store_snapshot_and_returns_all_exact_sections()
    {
        TrackingWorkspaceStore store = new();
        WorkspaceService workspaceService = CreateWorkspaceService(
            store,
            new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlCharacterSectionQueries(new CharacterSectionService()),
            new XmlCharacterMetadataCommands(new CharacterFileService()));
        WorkspaceImportResult imported = workspaceService.Import(CreateScopedImportDocument("Batch"));

        CommandResult<WorkspaceOverviewProjection> result = workspaceService.GetOverview(imported.Id);

        Assert.IsTrue(result.Success, result.Error);
        Assert.IsNotNull(result.Value);
        Assert.AreEqual(1, store.GetCallCount);
        Assert.AreEqual(imported.Id, result.Value.Workspace.Id);
        Assert.AreEqual(imported.ContentRevision, result.Value.Workspace.ContentRevision);
        Assert.AreEqual("Batch", result.Value.Overview.Profile.Name);
        Assert.AreEqual("Priority", result.Value.Overview.Build.BuildMethod);
        Assert.IsTrue(result.Value.Validation.IsValid);
    }

    [TestMethod]
    public void Import_get_profile_update_and_save_roundtrip()
    {
        const string xml = "<character><name>Neo</name><alias>The One</alias><metatype>Human</metatype><buildmethod>Priority</buildmethod><createdversion>1.0</createdversion><appversion>1.0</appversion><karma>15</karma><nuyen>2500</nuyen><created>True</created><gameedition>SR5</gameedition><settings>default.xml</settings><gameplayoption>Standard</gameplayoption><gameplayoptionqualitylimit>25</gameplayoptionqualitylimit><maxnuyen>10</maxnuyen><maxkarma>25</maxkarma><contactmultiplier>3</contactmultiplier><walk>2/1/0</walk><run>4/0/0</run><sprint>2/1/0</sprint><walkalt>2/1/0</walkalt><runalt>4/0/0</runalt><sprintalt>2/1/0</sprintalt><magenabled>False</magenabled><resenabled>False</resenabled><depenabled>False</depenabled><newskills><skills><skill><guid>s1</guid><suid>suid1</suid><skillcategory>Combat</skillcategory><isknowledge>False</isknowledge><base>6</base><karma>0</karma></skill></skills></newskills></character>";

        IWorkspaceStore store = new InMemoryWorkspaceStore();
        ICharacterFileQueries fileQueries = new XmlCharacterFileQueries(new CharacterFileService());
        ICharacterSectionQueries sectionQueries = new XmlCharacterSectionQueries(new CharacterSectionService());
        ICharacterMetadataCommands metadataCommands = new XmlCharacterMetadataCommands(new CharacterFileService());
        WorkspaceService workspaceService = CreateWorkspaceService(store, fileQueries, sectionQueries, metadataCommands);

        WorkspaceImportResult imported = workspaceService.Import(new WorkspaceImportDocument(xml, RulesetId: RulesetDefaults.Sr5, Format: WorkspaceDocumentFormat.NativeXml));
        Assert.IsFalse(string.IsNullOrWhiteSpace(imported.Id.Value));
        Assert.AreEqual("Neo", imported.Summary.Name);
        Assert.AreEqual("sr5", imported.RulesetId);
        Assert.IsFalse(string.IsNullOrWhiteSpace(imported.ImportReceiptId));
        // A legacy settings filename does not retain a standalone source binding.
        Assert.AreEqual(WorkspacePortabilityCompatibilityStates.CompatibleWithWarnings, imported.Portability?.CompatibilityState);
        Assert.AreEqual(WorkspacePortabilityCompatibilityStates.CompatibleWithWarnings, imported.Portability?.Compatibility?.State);
        CollectionAssert.AreEqual(new[] { "format-review-required" }, imported.Portability?.Compatibility?.WarningCodes.ToArray());
        CollectionAssert.AreEqual(Array.Empty<string>(), imported.Portability?.Compatibility?.BlockingCodes.ToArray());
        var missingSettings = imported.Portability!.Notes.Single(note => note.Code == "missing-settings");
        Assert.AreEqual(WorkspacePortabilityNoteSeverities.Warning, missingSettings.Severity);
        Assert.AreEqual(
            "This character-only import has no retained standalone settings binding. Import a complete private rule environment from the source installation, including the original selected settings file and its ordered custom data.",
            missingSettings.Summary);
        Assert.AreEqual(missingSettings.Summary, imported.Portability.NextSafeAction);
        Assert.AreEqual(WorkspacePortabilityOutputKinds.NativeWorkspaceXml, imported.Portability?.OutputKind);
        Assert.AreEqual(WorkspacePortabilityLossStates.None, imported.Portability?.Loss?.State);
        Assert.AreEqual(imported.ImportReceiptId, imported.Portability?.Provenance?.ReceiptId);
        Assert.AreEqual(2, imported.Portability?.Lineage?.Count);
        Assert.IsNotNull(imported.WorkflowDeterministicReceipt);
        Assert.AreEqual("governed", imported.WorkflowDeterministicReceipt?.WorkflowStatePosture);
        Assert.IsFalse(string.IsNullOrWhiteSpace(imported.WorkflowDeterministicReceipt?.ReceiptScopeId));
        CollectionAssert.AreEqual(
            new[]
            {
                "workflow:workflow-state",
                "workflow:contacts",
                "workflow:lifestyles",
                "workflow:notes"
            },
            imported.WorkflowDeterministicReceipt?.CoveredWorkflowRouteIds.ToArray());
        CollectionAssert.AreEqual(Array.Empty<string>(), imported.WorkflowDeterministicReceipt?.MissingWorkflowRouteIds.ToArray());
        StringAssert.Contains(imported.Portability?.ReceiptSummary ?? string.Empty, "Portable import completed");
        StringAssert.Contains(imported.Portability?.ProvenanceSummary ?? string.Empty, imported.Id.Value);
        Assert.AreEqual(xml, workspaceService.GetWorkspace(imported.Id).Value?.Document.Content);
        IReadOnlyList<WorkspaceListItem> listed = workspaceService.List();
        Assert.IsTrue(listed.Any(item => string.Equals(item.Id.Value, imported.Id.Value, StringComparison.Ordinal)));
        Assert.AreEqual("sr5", listed.First(item => string.Equals(item.Id.Value, imported.Id.Value, StringComparison.Ordinal)).RulesetId);

        var profile = workspaceService.GetProfile(imported.Id);
        Assert.IsNotNull(profile);
        Assert.AreEqual("Neo", profile.Name);

        var rules = workspaceService.GetRules(imported.Id);
        Assert.IsNotNull(rules);
        Assert.AreEqual("SR5", rules.GameEdition);

        var movement = workspaceService.GetMovement(imported.Id);
        Assert.IsNotNull(movement);
        Assert.AreEqual("2/1/0", movement.Walk);

        var build = workspaceService.GetBuild(imported.Id);
        Assert.IsNotNull(build);
        Assert.AreEqual("Priority", build.BuildMethod);

        var awakening = workspaceService.GetAwakening(imported.Id);
        Assert.IsNotNull(awakening);
        Assert.IsFalse(awakening.MagEnabled);

        var section = workspaceService.GetSection(imported.Id, "skills") as CharacterSkillsSection;
        Assert.IsNotNull(section);
        Assert.AreEqual(1, section.Count);

        var update = workspaceService.UpdateMetadata(
            imported.Id,
            new UpdateWorkspaceMetadata("Updated", "Alias", "Notes")
            {
                GameNotes = "Game Notes",
                GroupNotes = "Group Notes"
            });
        Assert.IsTrue(update.Success);
        Assert.AreEqual("Updated", update.Value?.Name);
        Assert.AreEqual("Notes", update.Value?.CharacterNotes);
        Assert.AreEqual("Game Notes", update.Value?.GameNotes);
        Assert.AreEqual("Group Notes", update.Value?.GroupNotes);

        var save = workspaceService.Save(imported.Id);
        Assert.IsTrue(save.Success);
        Assert.AreEqual(imported.Id, save.Value?.Id);
        Assert.IsGreaterThan(0, save.Value?.DocumentLength ?? 0);
        Assert.AreEqual("sr5", save.Value?.RulesetId);
        Assert.IsFalse(string.IsNullOrWhiteSpace(save.Value?.ReceiptId));
        Assert.IsNotNull(save.Value?.WorkflowDeterministicReceipt);

        var download = workspaceService.Download(imported.Id);
        Assert.IsTrue(download.Success);
        Assert.AreEqual("sr5", download.Value?.RulesetId);
        Assert.IsFalse(string.IsNullOrWhiteSpace(download.Value?.ReceiptId));
        Assert.IsNotNull(download.Value?.WorkflowDeterministicReceipt);
        Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, download.Value?.Format);
        byte[] downloadedBytes = Convert.FromBase64String(download.Value!.ContentBase64);
        using var downloadedStream = new MemoryStream(downloadedBytes);
        XElement downloadedCharacter = XElement.Load(downloadedStream);
        downloadedStream.Position = 0;
        using var reader = new StreamReader(downloadedStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        string downloadedXml = reader.ReadToEnd();
        XElement expectedCharacter = XElement.Parse(xml);
        expectedCharacter.SetElementValue("name", "Updated");
        expectedCharacter.SetElementValue("alias", "Alias");
        expectedCharacter.SetElementValue("notes", "Notes");
        expectedCharacter.SetElementValue("gamenotes", "Game Notes");
        expectedCharacter.SetElementValue("groupnotes", "Group Notes");
        Assert.IsTrue(XNode.DeepEquals(expectedCharacter, downloadedCharacter),
            "Metadata update and save must preserve every other native character field.");
        Assert.AreEqual(downloadedXml, workspaceService.GetWorkspace(imported.Id).Value?.Document.Content);

        var export = workspaceService.Export(imported.Id);
        Assert.IsTrue(export.Success);
        Assert.AreEqual("sr5", export.Value?.RulesetId);
        Assert.IsFalse(string.IsNullOrWhiteSpace(export.Value?.PackageId));
        Assert.IsNotNull(export.Value?.WorkflowDeterministicReceipt);
        Assert.IsNotNull(export.Value?.ExchangeDeterministicReceipt);
        Assert.AreEqual("export", export.Value?.ExchangeDeterministicReceipt?.SurfaceKind);
        Assert.AreEqual("governed", export.Value?.ExchangeDeterministicReceipt?.RuleEnvironmentPosture);
        Assert.AreEqual("default.xml", export.Value?.ExchangeDeterministicReceipt?.SettingsProfile);
        Assert.AreEqual("Standard", export.Value?.ExchangeDeterministicReceipt?.GameplayOption);
        DataExportBundle exported = JsonSerializer.Deserialize<DataExportBundle>(
            Convert.FromBase64String(export.Value!.ContentBase64))!;
        Assert.AreEqual(downloadedXml, exported.NativeWorkspace?.Payload);

        var print = workspaceService.Print(imported.Id);
        Assert.IsTrue(print.Success);
        Assert.AreEqual("sr5", print.Value?.RulesetId);
        Assert.IsFalse(string.IsNullOrWhiteSpace(print.Value?.ReceiptId));
        Assert.IsNotNull(print.Value?.WorkflowDeterministicReceipt);
        Assert.IsNotNull(print.Value?.ExchangeDeterministicReceipt);
        Assert.AreEqual("print", print.Value?.ExchangeDeterministicReceipt?.SurfaceKind);
        Assert.AreEqual(
            export.Value?.ExchangeDeterministicReceipt?.RuleEnvironmentFingerprint,
            print.Value?.ExchangeDeterministicReceipt?.RuleEnvironmentFingerprint);

        bool closed = workspaceService.Close(imported.Id);
        Assert.IsTrue(closed);
        Assert.IsFalse(workspaceService.List().Any(item => string.Equals(item.Id.Value, imported.Id.Value, StringComparison.Ordinal)));
    }

    [TestMethod]
    public void Import_get_build_lab_projection_from_sr5_workspace()
    {
        const string xml = "<character><name>Neo</name><alias>The One</alias><metatype>Human</metatype><concept>Street Samurai</concept><buildmethod>Priority</buildmethod><createdversion>1.0</createdversion><appversion>1.0</appversion><karma>15</karma><nuyen>2500</nuyen><created>True</created><gameedition>SR5</gameedition><settings>default.xml</settings><gameplayoption>Standard</gameplayoption><gameplayoptionqualitylimit>25</gameplayoptionqualitylimit><maxnuyen>10</maxnuyen><maxkarma>25</maxkarma><contactmultiplier>3</contactmultiplier><walk>2/1/0</walk><run>4/0/0</run><sprint>2/1/0</sprint><walkalt>2/1/0</walkalt><runalt>4/0/0</runalt><sprintalt>2/1/0</sprintalt><magenabled>False</magenabled><resenabled>False</resenabled><depenabled>False</depenabled><newskills><skills><skill><guid>s1</guid><suid>suid1</suid><skillcategory>Combat</skillcategory><isknowledge>False</isknowledge><base>6</base><karma>0</karma></skill></skills></newskills></character>";

        IWorkspaceStore store = new InMemoryWorkspaceStore();
        ICharacterFileQueries fileQueries = new XmlCharacterFileQueries(new CharacterFileService());
        ICharacterSectionQueries sectionQueries = new XmlCharacterSectionQueries(new CharacterSectionService());
        ICharacterMetadataCommands metadataCommands = new XmlCharacterMetadataCommands(new CharacterFileService());
        WorkspaceService workspaceService = CreateWorkspaceService(store, fileQueries, sectionQueries, metadataCommands);

        WorkspaceImportResult imported = workspaceService.Import(new WorkspaceImportDocument(xml, RulesetDefaults.Sr5, WorkspaceDocumentFormat.NativeXml));
        BuildLabConceptIntakeProjection? projection = workspaceService.GetSection(imported.Id, "build-lab") as BuildLabConceptIntakeProjection;

        Assert.IsNotNull(projection);
        Assert.AreEqual(imported.Id.Value, projection.WorkspaceId);
        Assert.AreEqual("workflow.build-lab", projection.WorkflowId);
        Assert.AreEqual("sr5", projection.RulesetId);
        Assert.AreEqual("Priority", projection.BuildMethod);
        Assert.IsTrue(projection.Variants.Count > 0);
        Assert.IsTrue(projection.ProgressionTimelines.Count > 0);
        Assert.IsTrue(projection.Actions.Any(action => string.Equals(action.ActionId, "next-variants", StringComparison.Ordinal)));
        Assert.IsTrue(projection.Actions.Any(action => string.Equals(action.ActionId, "open-json-exchange", StringComparison.Ordinal)));
        Assert.IsTrue(projection.Actions.Any(action => string.Equals(action.ActionId, "open-print-pdf-export", StringComparison.Ordinal)));
        Assert.IsTrue(projection.Actions.Any(action => string.Equals(action.ActionId, "open-replay-timeline", StringComparison.Ordinal)));
        Assert.IsTrue(projection.Actions.Any(action => string.Equals(action.ActionId, "open-session-recap", StringComparison.Ordinal)));
        Assert.IsTrue(projection.Actions.Any(action => string.Equals(action.ActionId, "open-run-module", StringComparison.Ordinal)));
        Assert.IsTrue(projection.ExportTargets?.Any(target => string.Equals(target.TargetId, "target.json-exchange", StringComparison.Ordinal)
            && string.Equals(target.WorkflowId, "workflow.exchange.json", StringComparison.Ordinal)) == true);
        Assert.IsTrue(projection.ExportTargets?.Any(target => string.Equals(target.TargetId, "target.print-pdf-export", StringComparison.Ordinal)
            && string.Equals(target.WorkflowId, "workflow.export.pdf", StringComparison.Ordinal)) == true);
        Assert.IsTrue(projection.ExportTargets?.Any(target => string.Equals(target.TargetId, "target.replay-timeline", StringComparison.Ordinal)
            && string.Equals(target.WorkflowId, "workflow.replay.timeline", StringComparison.Ordinal)) == true);
        Assert.IsTrue(projection.ExportTargets?.Any(target => string.Equals(target.TargetId, "target.session-recap", StringComparison.Ordinal)
            && string.Equals(target.WorkflowId, "workflow.recap.session", StringComparison.Ordinal)) == true);
        Assert.IsTrue(projection.ExportTargets?.Any(target => string.Equals(target.TargetId, "target.run-module", StringComparison.Ordinal)
            && string.Equals(target.WorkflowId, "workflow.module.run", StringComparison.Ordinal)) == true);
    }

    [TestMethod]
    public void Import_accepts_xml_with_utf8_bom_prefix()
    {
        const string xml = "\uFEFF<character><name>BOM Runner</name><alias>BOM</alias><metatype>Human</metatype><buildmethod>Priority</buildmethod><createdversion>1.0</createdversion><appversion>1.0</appversion><karma>0</karma><nuyen>0</nuyen><created>True</created></character>";

        IWorkspaceStore store = new InMemoryWorkspaceStore();
        ICharacterFileQueries fileQueries = new XmlCharacterFileQueries(new CharacterFileService());
        ICharacterSectionQueries sectionQueries = new XmlCharacterSectionQueries(new CharacterSectionService());
        ICharacterMetadataCommands metadataCommands = new XmlCharacterMetadataCommands(new CharacterFileService());
        WorkspaceService workspaceService = CreateWorkspaceService(store, fileQueries, sectionQueries, metadataCommands);

        WorkspaceImportResult imported = workspaceService.Import(new WorkspaceImportDocument(xml, RulesetDefaults.Sr5, WorkspaceDocumentFormat.NativeXml));
        Assert.IsFalse(string.IsNullOrWhiteSpace(imported.Id.Value));
        Assert.AreEqual("BOM Runner", imported.Summary.Name);
        Assert.AreEqual("BOM", imported.Summary.Alias);
    }

    [DataTestMethod]
    [DataRow("sr4")]
    [DataRow("sr5")]
    [DataRow("sr6")]
    public void Export_import_roundtrip_preserves_native_character_and_inline_sources(string rulesetId)
    {
        WorkspaceService service = CreatePortableRoundTripService();
        OwnerScope owner = new("portable-owner@example.com");
        string xml = PortableRoundTripXml(rulesetId);
        WorkspaceImportResult original = service.Import(owner, new(xml, rulesetId));
        // Native payload fidelity is independent of missing external rule authority.
        Assert.AreEqual(xml, service.GetWorkspace(owner, original.Id).Value?.Document.Content);
        bool missingStandaloneSr5Settings = rulesetId == "sr5";
        Assert.AreEqual(missingStandaloneSr5Settings
            ? WorkspacePortabilityCompatibilityStates.CompatibleWithWarnings
            : WorkspacePortabilityCompatibilityStates.Compatible, original.Portability?.CompatibilityState);
        CollectionAssert.AreEqual(missingStandaloneSr5Settings
            ? new[] { "format-review-required" } : Array.Empty<string>(),
            original.Portability?.Compatibility?.WarningCodes.ToArray());
        Assert.AreEqual(WorkspacePortabilityLossStates.None, original.Portability?.Loss?.State);
        CollectionAssert.AreEqual(Array.Empty<string>(), original.Portability?.Loss?.AffectedSections.ToArray());
        Assert.AreEqual(missingStandaloneSr5Settings, original.Portability?.Notes.Any(note => note.Code == "missing-settings"
            && note.Severity == WorkspacePortabilityNoteSeverities.Warning) == true);
        StringAssert.Contains(original.Portability!.Loss!.Summary,
            "external source files require the separate continuation and source-admission paths");
        Assert.IsTrue(service.Save(owner, original.Id, original.ContentRevision).Success);
        WorkspaceDocumentSnapshot before = service.GetWorkspace(owner, original.Id).Value!;

        CommandResult<WorkspaceExportReceipt> exported = service.Export(owner, original.Id);
        Assert.IsTrue(exported.Success);
        Assert.IsNotNull(exported.Value);
        WorkspaceExportReceipt receipt = exported.Value;
        Assert.AreEqual(WorkspaceDocumentFormat.Json, receipt.Format);
        byte[] bytes = Convert.FromBase64String(receipt.ContentBase64);
        DataExportBundle bundle = JsonSerializer.Deserialize<DataExportBundle>(bytes)!;
        Assert.IsNotNull(bundle.NativeWorkspace);
        Assert.AreEqual(xml, bundle.NativeWorkspace.Payload);
        Assert.AreEqual(before.Document.PayloadEnvelope, bundle.NativeWorkspace);
        Assert.AreEqual(bytes.Length, receipt.DocumentLength);
        Assert.IsTrue(receipt.Portability?.Notes.Any(note => note.Code == "native-character-scope") == true);

        // Blank outer ruleset exercises explicit native-envelope detection.
        WorkspaceImportResult imported = service.Import(owner,
            WorkspaceImportDocument.FromUtf8Bytes(bytes, string.Empty, receipt.Format));
        WorkspaceDocumentSnapshot after = service.GetWorkspace(owner, imported.Id).Value!;
        Assert.AreNotEqual(original.Id, imported.Id);
        Assert.AreEqual(rulesetId, imported.RulesetId);
        Assert.AreEqual(before.Document.PayloadEnvelope, after.Document.PayloadEnvelope);
        Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, after.Document.Format);
        Assert.AreEqual(1L, imported.ContentRevision);
        Assert.AreEqual(0L, imported.SavedRevision);
        Assert.AreEqual(xml, after.Document.Content); // Includes every unknown source/amend/spell field.
        Assert.AreEqual(WorkspaceDocumentAuxiliaryState.Empty, after.Document.AuxiliaryState);
        Assert.AreEqual(before, service.GetWorkspace(owner, original.Id).Value);
        Assert.HasCount(0, service.List(new OwnerScope("other-owner@example.com")));
        Assert.HasCount(0, service.List());

        Assert.AreEqual(WorkspacePortabilityCompatibilityStates.CompatibleWithWarnings,
            imported.Portability?.CompatibilityState);
        Assert.AreEqual(WorkspacePortabilityLossStates.None, imported.Portability?.Loss?.State);
        CollectionAssert.AreEqual(new[] { "format-review-required" },
            imported.Portability?.Compatibility?.WarningCodes.ToArray());
        Assert.AreEqual(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            imported.Portability?.PayloadSha256);
        Assert.AreEqual(imported.ImportReceiptId, imported.Portability?.Provenance?.ReceiptId);
        Assert.AreEqual(receipt.Portability?.PayloadSha256, imported.Portability?.PayloadSha256);

        // Subsequent save, native download and portable re-export use the native codec,
        // rather than leaving JSON-labelled XML in the workspace store.
        Assert.IsTrue(service.Save(owner, imported.Id, imported.ContentRevision).Success);
        WorkspaceDownloadReceipt downloaded = service.Download(owner, imported.Id).Value!;
        Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, downloaded.Format);
        Assert.AreEqual(xml, Encoding.UTF8.GetString(Convert.FromBase64String(downloaded.ContentBase64)));
        WorkspaceExportReceipt reexported = service.Export(owner, imported.Id).Value!;
        Assert.AreEqual(receipt.ContentBase64, reexported.ContentBase64);
    }

    [TestMethod]
    public void Portable_envelope_errors_are_format_failures_before_storage()
    {
        WorkspaceService service = CreatePortableRoundTripService();
        const string ruleset = "sr5";
        WorkspaceImportResult original = service.Import(new(PortableRoundTripXml(ruleset), ruleset));
        WorkspaceDocumentSnapshot before = service.GetWorkspace(original.Id).Value!;
        string json = Encoding.UTF8.GetString(Convert.FromBase64String(service.Export(original.Id).Value!.ContentBase64));
        var bundle = JsonNode.Parse(json)!.AsObject();
        var native = bundle[nameof(DataExportBundle.NativeWorkspace)]!.AsObject();

        void Reject(string text)
        {
            Assert.ThrowsExactly<FormatException>(() =>
                service.Import(new(text, ruleset, WorkspaceDocumentFormat.Json)));
            Assert.HasCount(1, service.List());
            Assert.AreEqual(before, service.GetWorkspace(original.Id).Value);
        }

        Reject("{\"NativeWorkspace\":null," + json[1..]);
        Reject("{\"Sr6Derived\":{}," + json[1..]);
        Reject("{\"Weapons\":{},\"Armors\":{}," + json[1..]);
        native[nameof(WorkspacePayloadEnvelope.Payload)] = "<character><gameedition>SR6</gameedition></character>";
        Reject(bundle.ToJsonString());
        native[nameof(WorkspacePayloadEnvelope.SchemaVersion)] = "unexpected";
        Reject(bundle.ToJsonString());
    }

    [DataTestMethod]
    [DataRow("sr4", "SR4A")]
    [DataRow("sr5", "Shadowrun 5th Edition")]
    [DataRow("sr6", "Shadowrun 6")]
    public void Portable_envelope_requires_every_structural_edition_to_match(string ruleset, string alternate)
    {
        WorkspaceService service = CreatePortableRoundTripService();
        string xml = PortableRoundTripXml(ruleset);
        string marker = $"<gameedition>{ruleset.ToUpperInvariant()}</gameedition>";
        string invalid = ruleset == "sr6" ? "SR5" : "SR6";
        string good = $"<edition>{alternate}</edition>";
        var original = service.Import(new(xml, ruleset));
        var before = service.GetWorkspace(original.Id).Value!;
        var bundle = JsonNode.Parse(Convert.FromBase64String(service.Export(original.Id).Value!.ContentBase64))!.AsObject();
        var native = bundle[nameof(DataExportBundle.NativeWorkspace)]!.AsObject();
        WorkspaceImportResult Import(string payload)
        {
            native[nameof(WorkspacePayloadEnvelope.Payload)] = payload;
            return service.Import(new(bundle.ToJsonString(), ruleset, WorkspaceDocumentFormat.Json));
        }

        foreach (string fields in new[]
        {
            $"<edition>{invalid}</edition>", marker + $"<edition>{invalid}</edition>",
            good + good, "<edition/>", "<edition>unknown</edition>",
            $"<edition><name>{alternate}</name></edition>", $"<gameedition><id>{alternate}</id></gameedition>"
        })
            Assert.ThrowsExactly<FormatException>(() => Import(xml.Replace(marker, fields, StringComparison.Ordinal)));
        Assert.ThrowsExactly<FormatException>(() => Import(marker));
        Assert.ThrowsExactly<FormatException>(() => Import("<!DOCTYPE character>" + xml));
        Assert.HasCount(1, service.List());
        Assert.AreEqual(before, service.GetWorkspace(original.Id).Value);

        foreach (string fields in new[] { good, good + marker, marker + $"<notes><edition>{invalid}</edition></notes>" })
        {
            string payload = xml.Replace(marker, fields, StringComparison.Ordinal);
            WorkspaceImportResult imported = Import(payload);
            Assert.AreEqual(ruleset, imported.RulesetId);
            Assert.AreEqual(payload, service.GetWorkspace(imported.Id).Value!.Document.Content);
        }
    }

    [DataTestMethod]
    [DataRow("sr4")]
    [DataRow("sr5")]
    [DataRow("sr6")]
    public void Export_import_refusals_preserve_saved_state(string rulesetId)
    {
        WorkspaceService service = CreatePortableRoundTripService();
        string xml = PortableRoundTripXml(rulesetId);
        WorkspaceImportResult original = service.Import(new(xml, rulesetId));
        Assert.IsTrue(service.Save(original.Id, original.ContentRevision).Success);
        WorkspaceDocumentSnapshot before = service.GetWorkspace(original.Id).Value!;
        WorkspaceExportReceipt receipt = service.Export(original.Id).Value!;
        string json = Encoding.UTF8.GetString(Convert.FromBase64String(receipt.ContentBase64));
        string foreign = rulesetId == "sr5" ? "sr6" : "sr5";
        List<WorkspaceImportDocument> refused =
        [
            new(json, foreign, receipt.Format),
            new(json, rulesetId, WorkspaceDocumentFormat.NativeXml),
            new(json, rulesetId, (WorkspaceDocumentFormat)99),
            new(xml, rulesetId, WorkspaceDocumentFormat.Json),
            new(json[..^1], rulesetId, receipt.Format),
            new(json.Replace("\"NativeWorkspace\":", "\"NativeWorkspace\": null, \"NativeWorkspace\":", StringComparison.Ordinal), rulesetId, receipt.Format)
        ];
        void AddMutation(Action<JsonObject> mutate)
        {
            JsonObject package = JsonNode.Parse(json)!.AsObject();
            mutate(package);
            refused.Add(new(package.ToJsonString(), rulesetId, receipt.Format));
        }
        AddMutation(package => package.Remove("NativeWorkspace")); // Legacy dossier is not reconstructable.
        AddMutation(package => package["NativeWorkspace"] = null);
        AddMutation(package => package["OwnerAuthority"] = "untrusted");
        AddMutation(package => package["NativeWorkspace"]!["RulesetId"] = foreign);
        AddMutation(package => package["NativeWorkspace"]!["SchemaVersion"] = 999);
        AddMutation(package => package["NativeWorkspace"]!["PayloadKind"] = foreign + "/chum5-xml");
        AddMutation(package => package["NativeWorkspace"]!["AuxiliaryState"] = new JsonObject());
        AddMutation(package => package["NativeWorkspace"]!.AsObject().Remove("Payload"));
        AddMutation(package => package["NativeWorkspace"]!["Payload"] = "<character>");
        AddMutation(package => package["NativeWorkspace"]!["Payload"] = xml.Replace("<metatype>Human</metatype>", "", StringComparison.Ordinal));
        AddMutation(package => package["NativeWorkspace"]!["Payload"] = xml.Replace(rulesetId.ToUpperInvariant(), foreign.ToUpperInvariant(), StringComparison.Ordinal));
        AddMutation(package => package["NativeWorkspace"]!["Payload"] = xml.Replace("</character>", "<gameedition>SR5</gameedition></character>", StringComparison.Ordinal));
        AddMutation(package => package["NativeWorkspace"]!["Payload"] = xml.Replace("</character>", "<creationbootstrap /></character>", StringComparison.Ordinal));

        foreach (WorkspaceImportDocument invalid in refused)
        {
            Exception? failure = null;
            try { service.Import(invalid); }
            catch (Exception exception) { failure = exception; }
            Assert.IsNotNull(failure, "Malformed, foreign, authority-bearing or wrongly labelled input must be refused.");
            Assert.HasCount(1, service.List());
            Assert.AreEqual(before, service.GetWorkspace(original.Id).Value,
                "Refused imports must leave the saved document and both revisions unchanged.");
        }
    }

    [TestMethod]
    public void Export_import_roundtrip_keeps_legacy_native_without_edition_marker()
    {
        WorkspaceService service = CreatePortableRoundTripService();
        string xml = PortableRoundTripXml("sr5").Replace("<gameedition>SR5</gameedition>", "", StringComparison.Ordinal);
        WorkspaceImportResult original = service.Import(new(xml, "sr5"));
        WorkspaceExportReceipt receipt = service.Export(original.Id).Value!;
        WorkspaceImportResult imported = service.Import(WorkspaceImportDocument.FromUtf8Bytes(
            Convert.FromBase64String(receipt.ContentBase64), receipt.RulesetId, receipt.Format));
        Assert.AreEqual(xml, service.GetWorkspace(imported.Id).Value!.Document.Content);
        Assert.AreEqual("sr5", imported.RulesetId);
    }

    [TestMethod]
    public void Export_import_uses_native_truth_instead_of_projected_summary()
    {
        WorkspaceService service = CreatePortableRoundTripService();
        WorkspaceImportResult original = service.Import(new(PortableRoundTripXml("sr5"), "sr5"));
        WorkspaceExportReceipt receipt = service.Export(original.Id).Value!;
        JsonObject package = JsonNode.Parse(Convert.FromBase64String(receipt.ContentBase64))!.AsObject();
        package["Summary"]!["Name"] = "Untrusted projection";
        WorkspaceImportResult imported = service.Import(new(package.ToJsonString(), "sr5", receipt.Format));
        Assert.AreEqual(original.Summary.Name, imported.Summary.Name);
        Assert.AreEqual(PortableRoundTripXml("sr5"), service.GetWorkspace(imported.Id).Value!.Document.Content);
    }

    [TestMethod]
    public void Portable_envelope_dispatch_preserves_sr6_hero_lab_json_import()
    {
        const string json = """
            {"metadata":{"gameCode":"SR6","gameName":"Shadowrun Sixth World"},
             "actors":{"actor_1":{"name":"Hero Lab Runner","gameValues":{"buildMethod":"Priority"},"items":{}}}}
            """;
        WorkspaceService service = CreatePortableRoundTripService();
        // Keep the original sparse case. An actor name alone cannot establish
        // a completed character or the source versions of an export.
        var refusal = Assert.ThrowsExactly<InvalidOperationException>(() =>
            service.Import(new(json, "sr6", WorkspaceDocumentFormat.Json)));
        StringAssert.Contains(refusal.Message, "metatype");

        string complete = PreservationHeroLabJson.Replace("Preserved HLO Runner", "Hero Lab Runner", StringComparison.Ordinal);
        WorkspaceImportResult imported = service.Import(new(complete, "sr6", WorkspaceDocumentFormat.Json));
        Assert.AreEqual("Hero Lab Runner", imported.Summary.Name);
        Assert.AreEqual("sr6", imported.RulesetId);
        Assert.IsTrue(service.Validate(imported.Id)!.IsValid);
        var download = service.Download(imported.Id).Value!;
        Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, download.Format);
        var fresh = CreatePortableRoundTripService();
        var reopened = fresh.Import(new(Encoding.UTF8.GetString(Convert.FromBase64String(download.ContentBase64)),
            null, download.Format));
        Assert.IsTrue(fresh.Validate(reopened.Id)!.IsValid);
        Assert.AreEqual(imported.Summary.Name, reopened.Summary.Name);
    }

    [DataTestMethod]
    [DataRow("sr4", "Shadowrun Fourth Edition")]
    [DataRow("sr5", "5")]
    [DataRow("sr6", "Shadowrun 6th Edition")]
    public void Native_xml_import_preserves_supported_editions_in_fresh_service_roundtrips(string ruleset, string alternate)
    {
        string marker = $"<gameedition>{ruleset.ToUpperInvariant()}</gameedition>";
        string alias = $"<edition> {alternate} </edition>";
        string foreign = ruleset == "sr6" ? "SR5" : "SR6";
        string[] fields =
        [
            "", // Explicit rulesets still support older markerless characters.
            alias,
            marker + alias,
            alias + marker,
            marker + $"<!-- <edition>{foreign}</edition> --><notes><edition>{foreign}</edition></notes>"
                + $"<vendor:edition xmlns:vendor=\"urn:test:source\">{foreign}</vendor:edition>"
        ];
        foreach (string editions in fields)
        {
            string xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n"
                + PortableRoundTripXml(ruleset).Replace(marker, editions, StringComparison.Ordinal)
                    .Replace("\n", "\r\n", StringComparison.Ordinal);
            string[] selections = editions.Length == 0 ? [ruleset] : [ruleset, ""];
            foreach (string selection in selections)
            {
                WorkspaceService source = CreatePortableRoundTripService();
                WorkspaceImportResult original = source.Import(new(xml, selection));
                Assert.AreEqual(ruleset, original.RulesetId);
                Assert.AreEqual(xml, source.GetWorkspace(original.Id).Value!.Document.Content);
                CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(xml),
                    Convert.FromBase64String(source.Download(original.Id).Value!.ContentBase64));

                WorkspaceExportReceipt exported = source.Export(original.Id).Value!;
                WorkspaceService fresh = CreatePortableRoundTripService();
                WorkspaceImportResult restored = fresh.Import(WorkspaceImportDocument.FromUtf8Bytes(
                    Convert.FromBase64String(exported.ContentBase64), "", exported.Format));
                WorkspaceDocumentSnapshot snapshot = fresh.GetWorkspace(restored.Id).Value!;
                Assert.AreEqual(ruleset, restored.RulesetId);
                Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, snapshot.Document.Format);
                Assert.AreEqual(xml, snapshot.Document.Content);
                Assert.AreEqual(exported.ContentBase64, fresh.Export(restored.Id).Value!.ContentBase64);
            }
        }
    }

    [DataTestMethod]
    [DataRow("sr4", false)]
    [DataRow("sr5", false)]
    [DataRow("sr6", false)]
    [DataRow("sr4", true)]
    [DataRow("sr5", true)]
    [DataRow("sr6", true)]
    public void Native_xml_import_rejects_invalid_editions_without_storage(string ruleset, bool scoped)
    {
        TrackingWorkspaceStore store = new();
        WorkspaceService service = CreatePortableRoundTripService(store);
        OwnerScope owner = new("native-edition-owner@example.com");
        WorkspaceImportResult Import(string payload) => scoped
            ? service.Import(owner, new(payload, ruleset))
            : service.Import(new(payload, ruleset));
        string xml = PortableRoundTripXml(ruleset);
        WorkspaceImportResult original = Import(xml);
        Assert.IsTrue((scoped
            ? service.Save(owner, original.Id, original.ContentRevision)
            : service.Save(original.Id, original.ContentRevision)).Success);
        WorkspaceDocumentSnapshot ReadOriginal() => (scoped
            ? service.GetWorkspace(owner, original.Id)
            : service.GetWorkspace(original.Id)).Value!;
        WorkspaceDocumentSnapshot before = ReadOriginal();
        string marker = $"<gameedition>{ruleset.ToUpperInvariant()}</gameedition>";
        string edition = $"<edition>{ruleset.ToUpperInvariant()}</edition>";
        string foreign = ruleset == "sr6" ? "SR5" : "SR6";
        string[] invalidFields =
        [
            $"<gameedition>{foreign}</gameedition>",
            $"<edition>{foreign}</edition>",
            marker + $"<edition>{foreign}</edition>",
            $"<edition>{foreign}</edition>" + marker,
            edition + $"<gameedition>{foreign}</gameedition>",
            marker + marker,
            edition + edition,
            "<gameedition/>",
            "<edition> </edition>",
            "<gameedition>unsupported-private-edition</gameedition>",
            "<edition>unsupported-private-edition</edition>",
            marker + "<edition>unsupported-private-edition</edition>",
            $"<edition><name>{ruleset}</name></edition>",
            $"<gameedition><id>{ruleset}</id></gameedition>"
        ];
        string[] invalidPayloads =
        [
            .. invalidFields.Select(fields => xml.Replace(marker, fields, StringComparison.Ordinal)),
            marker,
            "<!DOCTYPE character>" + xml,
            xml + "<character />",
            xml.Replace("<character>", "<character xmlns=\"urn:foreign\">", StringComparison.Ordinal)
        ];
        foreach (string payload in invalidPayloads)
        {
            FormatException failure = Assert.ThrowsExactly<FormatException>(() => Import(payload));
            Assert.IsFalse(failure.Message.Contains("unsupported-private-edition", StringComparison.Ordinal));
            Assert.AreEqual(1, store.CreateCallCount, "Refused native XML must never reach either store creation overload.");
            Assert.HasCount(1, scoped ? service.List(owner) : service.List());
            Assert.AreEqual(before, ReadOriginal(), "Refused imports must preserve content and saved revisions.");
        }
    }

    [DataTestMethod]
    [DataRow(WorkspaceDocumentFormat.NativeXml, "custom opaque payload")]
    [DataRow(WorkspaceDocumentFormat.NativeXml, "<custom><edition>unsupported</edition></custom>")]
    [DataRow(WorkspaceDocumentFormat.NativeXml, "<character><edition>SR5</edition></character>")]
    [DataRow(WorkspaceDocumentFormat.Json, "{\"edition\":\"unsupported\",\"name\":\"Codec Runner\"}")]
    public void Native_edition_validation_preserves_custom_codec_payload_contracts(WorkspaceDocumentFormat format, string payload)
    {
        TrackingWorkspaceStore store = new();
        RecordingWorkspaceCodec codec = new();
        WorkspaceService service = new(store, new RulesetWorkspaceCodecResolver([codec]), new WorkspaceImportRulesetDetector());

        WorkspaceImportResult imported = service.Import(new(payload, "sr6", format));

        Assert.AreEqual(1, store.CreateCallCount);
        Assert.AreEqual("sr6", imported.RulesetId);
        Assert.AreEqual(payload, codec.LastSummaryEnvelope!.Payload);
        WorkspaceDocument document = service.GetWorkspace(imported.Id).Value!.Document;
        Assert.AreEqual(codec.PayloadKind, document.PayloadKind);
        Assert.AreEqual(format, document.Format);
        Assert.AreEqual(payload, document.Content);
    }

    [TestMethod]
    public void Native_edition_validation_preserves_bootstrap_authority_before_storage()
    {
        TrackingWorkspaceStore store = new();
        WorkspaceService service = CreatePortableRoundTripService(store);
        string xml = PortableRoundTripXml("sr6").Replace("</character>", "<creationbootstrap /></character>", StringComparison.Ordinal);

        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(
            () => service.Import(new(xml, "sr5")));

        StringAssert.Contains(failure.Message, "typed, resolver-bound atomic creation service");
        Assert.AreEqual(0, store.CreateCallCount);
    }

    [TestMethod]
    [DataRow("utf-8")]
    [DataRow("utf-16")]
    public void Saved_legacy_sr6_cold_read_download_and_export_reimport_preserve_native_payload(string encodingName)
    {
        string directory = Path.Combine(Path.GetTempPath(), "chummer-legacy-sr6-output-" + Guid.NewGuid().ToString("N"));
        try
        {
            string xml = $"<?xml version=\"1.0\" encoding=\"{encodingName}\"?>\r\n"
                + PortableRoundTripXml(RulesetDefaults.Sr6)
                    .Replace("Round Trip", "Café Runner", StringComparison.Ordinal)
                    .Replace("</character>", """
                        <!-- retain native whitespace, sources and extensions -->
                        <sr6creation stage="finalized"><passiveattributes /><derived>
                          <stat id="physical-monitor"><value>10</value></stat>
                        </derived></sr6creation></character>
                        """, StringComparison.Ordinal)
                    .Replace("\n", "\r\n", StringComparison.Ordinal);
            var legacy = new WorkspacePayloadEnvelope(RulesetDefaults.Sr6, 1, "workspace", xml);
            var store = new FileWorkspaceStore(directory);
            WorkspaceStoreMutationResult created = store.CreateWorkspaceDocument(new WorkspaceDocument(legacy));
            Assert.IsTrue(created.Success);
            CharacterWorkspaceId id = created.Entry!.Value.Id;
            Assert.IsTrue(CreatePortableRoundTripService(store).Save(id, created.Entry.Value.ContentRevision).Success);

            // Both the store and the service are new: no warm envelope can mask the legacy kind.
            WorkspaceService cold = CreatePortableRoundTripService(new FileWorkspaceStore(directory));
            WorkspaceDocumentSnapshot before = cold.GetWorkspace(id).Value!;
            Assert.AreEqual(legacy, before.Document.PayloadEnvelope);
            Assert.AreEqual(before.ContentRevision, before.SavedRevision);
            Assert.AreEqual("Café Runner", cold.GetSummary(id)?.Name);
            Assert.AreEqual("Source Keeper", cold.GetProfile(id)?.Alias);
            Assert.AreEqual(12m, cold.GetProgress(id)?.Karma);
            var derived = (Sr6SheetDerivedSection)cold.GetSection(id, "sheetderived")!;
            Assert.IsNull(derived.UnavailableReason);
            Assert.AreEqual(10, derived.PhysicalMonitor);

            CommandResult<WorkspaceDownloadReceipt> downloaded = cold.Download(id);
            Assert.IsTrue(downloaded.Success);
            Assert.IsNotNull(downloaded.Value);
            Assert.AreEqual(RulesetDefaults.Sr6, downloaded.Value.RulesetId);
            StringAssert.EndsWith(downloaded.Value.FileName, ".chum6");
            byte[] nativeBytes = Convert.FromBase64String(downloaded.Value.ContentBase64);
            Encoding encoding = Encoding.GetEncoding(encodingName);
            byte[] expectedBytes = encodingName == "utf-8" ? Encoding.UTF8.GetBytes(xml)
                : encoding.GetPreamble().Concat(encoding.GetBytes(xml)).ToArray();
            CollectionAssert.AreEqual(expectedBytes, nativeBytes);
            using var stream = new MemoryStream(nativeBytes, writable: false);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string nativeXml = reader.ReadToEnd();
            Assert.AreEqual(xml, nativeXml);

            CommandResult<WorkspaceExportReceipt> exported = cold.Export(id);
            Assert.IsTrue(exported.Success);
            Assert.IsNotNull(exported.Value);
            byte[] portableBytes = Convert.FromBase64String(exported.Value.ContentBase64);
            var bundle = JsonSerializer.Deserialize<DataExportBundle>(portableBytes)!;
            var canonical = legacy with { PayloadKind = Sr6WorkspaceCodec.Sr6PayloadKind };
            Assert.AreEqual(canonical, bundle.NativeWorkspace);
            Assert.AreEqual("Source Keeper", bundle.Profile?.Alias);
            Assert.AreEqual(10, bundle.Sr6Derived?.PhysicalMonitor);
            Assert.IsTrue(cold.Print(id).Success);

            WorkspaceService fresh = CreatePortableRoundTripService();
            WorkspaceImportResult nativeImport = fresh.Import(new(nativeXml, ""));
            WorkspaceImportResult portableImport = fresh.Import(WorkspaceImportDocument.FromUtf8Bytes(
                portableBytes, "", exported.Value.Format));
            foreach (CharacterWorkspaceId restored in new[] { nativeImport.Id, portableImport.Id })
            {
                Assert.AreEqual(canonical, fresh.GetWorkspace(restored).Value!.Document.PayloadEnvelope);
                CollectionAssert.AreEqual(nativeBytes, Convert.FromBase64String(fresh.Download(restored).Value!.ContentBase64));
                Assert.AreEqual(exported.Value.ContentBase64, fresh.Export(restored).Value!.ContentBase64);
            }
            Assert.AreEqual(before, CreatePortableRoundTripService(new FileWorkspaceStore(directory)).GetWorkspace(id).Value);

            CommandResult<WorkspaceMetadataResult> renamed = cold.UpdateMetadata(id, before.ContentRevision,
                new("Renamed", "Same runner", "Notes"));
            Assert.IsTrue(renamed.Success);
            Assert.AreEqual("Renamed", cold.GetProfile(id)?.Name);
            Assert.AreEqual("workspace", cold.GetWorkspace(id).Value!.Document.PayloadKind);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    [DataRow("<gameedition>SR6</gameedition>", WorkspaceDocumentFormat.NativeXml)]
    [DataRow("<workspace><character><gameedition>SR6</gameedition></character></workspace>", WorkspaceDocumentFormat.NativeXml)]
    [DataRow("<character xmlns=\"urn:foreign\"><gameedition>SR6</gameedition></character>", WorkspaceDocumentFormat.NativeXml)]
    [DataRow("<character><gameedition>SR6</gameedition>", WorkspaceDocumentFormat.NativeXml)]
    [DataRow("<character><gameedition>SR6</gameedition></character><character />", WorkspaceDocumentFormat.NativeXml)]
    [DataRow("<!DOCTYPE character><character><gameedition>SR6</gameedition></character>", WorkspaceDocumentFormat.NativeXml)]
    [DataRow("{\"gameedition\":\"SR6\"}", WorkspaceDocumentFormat.NativeXml)]
    [DataRow("<character><gameedition>SR6</gameedition></character>", WorkspaceDocumentFormat.Json)]
    [DataRow("<character><gameedition>SR6</gameedition></character>", (WorkspaceDocumentFormat)999)]
    public void Legacy_sr6_output_refuses_non_native_or_malformed_documents(string payload, WorkspaceDocumentFormat format)
    {
        ListWorkspaceStore store = new();
        CharacterWorkspaceId id = new("legacy-invalid-xml");
        store.Seed(id, new WorkspaceDocument(new WorkspacePayloadEnvelope(RulesetDefaults.Sr6, 1, "workspace", payload), format));
        WorkspaceService service = CreatePortableRoundTripService(store);
        AssertCorruptOutput(service.Export(id));
        AssertCorruptOutput(service.Download(id));
        AssertCorruptOutput(service.Print(id));
    }

    [TestMethod]
    [DataRow(1, "workspace")]
    [DataRow(0, "sr6/chum6-xml")]
    [DataRow(2, "sr6/chum6-xml")]
    [DataRow(1, "sr5/chum5-xml")]
    public void Legacy_output_compatibility_does_not_admit_noncanonical_portable_imports(int version, string kind)
    {
        TrackingWorkspaceStore store = new();
        WorkspaceService service = CreatePortableRoundTripService(store);
        WorkspaceImportResult original = service.Import(new(PortableRoundTripXml(RulesetDefaults.Sr6), RulesetDefaults.Sr6));
        WorkspaceDocumentSnapshot before = service.GetWorkspace(original.Id).Value!;
        var bundle = JsonNode.Parse(Convert.FromBase64String(service.Export(original.Id).Value!.ContentBase64))!.AsObject();
        var native = bundle[nameof(DataExportBundle.NativeWorkspace)]!.AsObject();
        native[nameof(WorkspacePayloadEnvelope.SchemaVersion)] = version;
        native[nameof(WorkspacePayloadEnvelope.PayloadKind)] = kind;

        Assert.ThrowsExactly<FormatException>(() => service.Import(new(bundle.ToJsonString(), "", WorkspaceDocumentFormat.Json)));
        Assert.AreEqual(1, store.CreateCallCount);
        Assert.AreEqual(before, service.GetWorkspace(original.Id).Value);
    }

    [TestMethod]
    [DataRow(-1, "workspace", "<gameedition>SR6</gameedition>")]
    [DataRow(0, "workspace", "<gameedition>SR6</gameedition>")]
    [DataRow(2, "workspace", "<gameedition>SR6</gameedition>")]
    [DataRow(0, "sr6/chum6-xml", "<gameedition>SR6</gameedition>")]
    [DataRow(1, "", "<gameedition>SR6</gameedition>")]
    [DataRow(1, "Workspace", "<gameedition>SR6</gameedition>")]
    [DataRow(1, "workspace", "")]
    [DataRow(1, "workspace", "<gameedition />")]
    [DataRow(1, "workspace", "<gameedition>unknown</gameedition>")]
    [DataRow(1, "workspace", "<gameedition>SR5</gameedition>")]
    [DataRow(1, "workspace", "<gameedition>SR6</gameedition><edition>SR5</edition>")]
    [DataRow(1, "workspace", "<gameedition>SR6</gameedition><gameedition>SR6</gameedition>")]
    [DataRow(1, "workspace", "<gameedition><edition>SR6</edition></gameedition>")]
    [DataRow(1, "workspace", "<!-- <gameedition>SR6</gameedition> --><notes><edition>SR6</edition></notes>")]
    [DataRow(2, "sr6/chum6-xml", "<gameedition>SR6</gameedition>")]
    [DataRow(1, "sr5/chum5-xml", "<gameedition>SR6</gameedition>")]
    [DataRow(1, "sr6/chum6-xml", "<gameedition>SR5</gameedition>")]
    [DataRow(1, "sr6/chum6-xml", "<gameedition>SR6</gameedition><edition>SR5</edition>")]
    [DataRow(1, "sr6/chum6-xml", "<edition>SR6</edition><edition>SR6</edition>")]
    public void Stored_sr6_metadata_conflicts_cannot_emit_a_file_or_receipt(int version, string kind, string fields)
    {
        // Simulate a historical record or store that did not pass through Import.
        ListWorkspaceStore store = new();
        CharacterWorkspaceId id = new("foreign-xml");
        store.Seed(id, new WorkspaceDocument(new WorkspacePayloadEnvelope(
            RulesetDefaults.Sr6, version, kind, $"<character>{fields}<name>Runner</name></character>")));
        WorkspaceService service = CreatePortableRoundTripService(store);
        AssertCorruptOutput(service.Export(id));
        AssertCorruptOutput(service.Download(id));
        AssertCorruptOutput(service.Print(id));
    }

    private static void AssertCorruptOutput<T>(CommandResult<T> result) where T : class
    {
        Assert.IsFalse(result.Success);
        Assert.IsNull(result.Value);
        Assert.AreEqual(WorkspaceOperationOutcome.Corrupt, result.OperationOutcome);
    }

    private static WorkspaceService CreatePortableRoundTripService(IWorkspaceStore? store = null) => CreateWorkspaceService(
        store ?? new InMemoryWorkspaceStore(),
        new XmlCharacterFileQueries(new CharacterFileService()),
        new XmlCharacterSectionQueries(new CharacterSectionService()),
        new XmlCharacterMetadataCommands(new CharacterFileService()),
        new Sr4WorkspaceCodec());

    private static string PortableRoundTripXml(string rulesetId) => $"""
        <character><name>Round Trip</name><alias>Source Keeper</alias><metatype>Human</metatype>
        <buildmethod>Priority</buildmethod><createdversion>1.0</createdversion><appversion>1.0</appversion>
        <karma>12</karma><nuyen>2500</nuyen><created>True</created><gameedition>{rulesetId.ToUpperInvariant()}</gameedition>
        <settings>custom-rules.xml</settings><gameplayoption>Standard</gameplayoption>
        <sources><source><name>Source fixture</name><guid>source-fixture</guid><opaque>keep source bytes</opaque></source></sources>
        <customdatadirectorynames><customdatadirectoryname>amend-fixture</customdatadirectoryname></customdatadirectorynames>
        <improvements><improvement><source>amend-fixture</source><opaque>keep rule closure</opaque></improvement></improvements>
        <spells><spell><name>Fixture spell</name><unknownruntime>keep complete spell</unknownruntime></spell></spells>
        <vendor:extension xmlns:vendor="urn:test:source"><vendor:amend revision="7">opaque &amp; preserved</vendor:amend></vendor:extension>
        </character>
        """;

    [TestMethod]
    public void Import_json_marks_portable_dossier_review_posture()
    {
        TrackingWorkspaceStore store = new();
        RecordingWorkspaceCodec codec = new();
        WorkspaceService workspaceService = new(store, new RulesetWorkspaceCodecResolver([codec]), new WorkspaceImportRulesetDetector());

        WorkspaceImportResult imported = workspaceService.Import(new WorkspaceImportDocument(
            "{\"name\":\"Codec Runner\"}",
            "sr6",
            WorkspaceDocumentFormat.Json));

        Assert.IsFalse(string.IsNullOrWhiteSpace(imported.Id.Value));
        Assert.AreEqual("sr6", imported.RulesetId);
        Assert.AreEqual(WorkspacePortabilityOutputKinds.PortableDossier, imported.Portability?.OutputKind);
        Assert.AreEqual(WorkspacePortabilityCompatibilityStates.CompatibleWithWarnings, imported.Portability?.CompatibilityState);
        Assert.AreEqual(WorkspacePortabilityLossStates.BoundedLoss, imported.Portability?.Loss?.State);
        Assert.AreEqual(WorkspacePortabilityRevocationStates.Revocable, imported.Portability?.Revocation?.State);
        Assert.AreEqual("workspace-portability:portable-dossier", imported.Portability?.Revocation?.FamilyId);
        CollectionAssert.AreEqual(new[] { "format-review-required" }, imported.Portability?.Compatibility?.WarningCodes?.ToArray());
        CollectionAssert.AreEqual(new[] { "native-workspace-review" }, imported.Portability?.Loss?.AffectedSections?.ToArray());
        Assert.AreEqual(imported.ImportReceiptId, imported.Portability?.Provenance?.ReceiptId);
        Assert.AreEqual(2, imported.Portability?.Lineage?.Count);
        StringAssert.Contains(imported.Portability?.PortabilityEnvelope?.Summary ?? string.Empty, "Inspect-first import posture");
        StringAssert.Contains(imported.Portability?.NextSafeAction ?? string.Empty, "export a fresh portable package");
    }

    [TestMethod]
    public void Import_reuses_content_addressed_receipt_ids_across_distinct_workspace_instances()
    {
        const string xml = "<character><name>Repeatable</name><alias>Receipt</alias><metatype>Human</metatype><buildmethod>Priority</buildmethod><createdversion>1.0</createdversion><appversion>1.0</appversion><karma>15</karma><nuyen>2500</nuyen><created>True</created><gameedition>SR5</gameedition><settings>default.xml</settings><gameplayoption>Standard</gameplayoption><notes>Stable notes</notes><gamenotes>Stable game notes</gamenotes><contacts><contact><name>Fixer</name></contact></contacts><lifestyles><lifestyle><name>Middle</name></lifestyle></lifestyles></character>";

        WorkspaceService workspaceService = CreateWorkspaceService(
            new InMemoryWorkspaceStore(),
            new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlCharacterSectionQueries(new CharacterSectionService()),
            new XmlCharacterMetadataCommands(new CharacterFileService()));

        WorkspaceImportResult first = workspaceService.Import(new WorkspaceImportDocument(xml, RulesetDefaults.Sr5, WorkspaceDocumentFormat.NativeXml));
        WorkspaceImportResult second = workspaceService.Import(new WorkspaceImportDocument(xml, RulesetDefaults.Sr5, WorkspaceDocumentFormat.NativeXml));

        Assert.AreNotEqual(first.Id.Value, second.Id.Value);
        Assert.AreEqual(first.ImportReceiptId, second.ImportReceiptId);
        Assert.AreEqual(first.Portability?.Provenance?.ReceiptId, second.Portability?.Provenance?.ReceiptId);
        Assert.AreEqual(first.WorkflowDeterministicReceipt?.ReceiptId, second.WorkflowDeterministicReceipt?.ReceiptId);
        Assert.AreEqual(first.WorkflowDeterministicReceipt?.ReceiptScopeId, second.WorkflowDeterministicReceipt?.ReceiptScopeId);

        CommandResult<WorkspaceSaveReceipt> firstSave = workspaceService.Save(first.Id);
        CommandResult<WorkspaceSaveReceipt> secondSave = workspaceService.Save(second.Id);
        Assert.IsTrue(firstSave.Success);
        Assert.IsTrue(secondSave.Success);
        Assert.AreEqual(firstSave.Value?.ReceiptId, secondSave.Value?.ReceiptId);
        Assert.AreEqual(firstSave.Value?.WorkflowDeterministicReceipt?.ReceiptId, secondSave.Value?.WorkflowDeterministicReceipt?.ReceiptId);
        Assert.AreEqual(firstSave.Value?.WorkflowDeterministicReceipt?.ReceiptScopeId, secondSave.Value?.WorkflowDeterministicReceipt?.ReceiptScopeId);

        CommandResult<WorkspaceDownloadReceipt> firstDownload = workspaceService.Download(first.Id);
        CommandResult<WorkspaceDownloadReceipt> secondDownload = workspaceService.Download(second.Id);
        Assert.IsTrue(firstDownload.Success);
        Assert.IsTrue(secondDownload.Success);
        Assert.AreEqual(firstDownload.Value?.ReceiptId, secondDownload.Value?.ReceiptId);
        Assert.AreEqual(firstDownload.Value?.WorkflowDeterministicReceipt?.ReceiptId, secondDownload.Value?.WorkflowDeterministicReceipt?.ReceiptId);
        Assert.AreEqual(firstDownload.Value?.WorkflowDeterministicReceipt?.ReceiptScopeId, secondDownload.Value?.WorkflowDeterministicReceipt?.ReceiptScopeId);

        CommandResult<WorkspaceExportReceipt> firstExport = workspaceService.Export(first.Id);
        CommandResult<WorkspaceExportReceipt> secondExport = workspaceService.Export(second.Id);
        Assert.IsTrue(firstExport.Success);
        Assert.IsTrue(secondExport.Success);
        Assert.AreEqual(firstExport.Value?.PackageId, secondExport.Value?.PackageId);
        Assert.AreEqual(firstExport.Value?.WorkflowDeterministicReceipt?.ReceiptId, secondExport.Value?.WorkflowDeterministicReceipt?.ReceiptId);
        Assert.AreEqual(firstExport.Value?.WorkflowDeterministicReceipt?.ReceiptScopeId, secondExport.Value?.WorkflowDeterministicReceipt?.ReceiptScopeId);

        CommandResult<WorkspacePrintReceipt> firstPrint = workspaceService.Print(first.Id);
        CommandResult<WorkspacePrintReceipt> secondPrint = workspaceService.Print(second.Id);
        Assert.IsTrue(firstPrint.Success);
        Assert.IsTrue(secondPrint.Success);
        Assert.AreEqual(firstPrint.Value?.ReceiptId, secondPrint.Value?.ReceiptId);
        Assert.AreEqual(firstPrint.Value?.WorkflowDeterministicReceipt?.ReceiptId, secondPrint.Value?.WorkflowDeterministicReceipt?.ReceiptId);
        Assert.AreEqual(firstPrint.Value?.WorkflowDeterministicReceipt?.ReceiptScopeId, secondPrint.Value?.WorkflowDeterministicReceipt?.ReceiptScopeId);
    }

    [TestMethod]
    public void Import_save_download_export_and_section_parse_support_every_checked_in_chummer5_fixture()
    {
        ICharacterFileQueries fileQueries = new XmlCharacterFileQueries(new CharacterFileService());
        ICharacterSectionQueries sectionQueries = new XmlCharacterSectionQueries(new CharacterSectionService());
        ICharacterMetadataCommands metadataCommands = new XmlCharacterMetadataCommands(new CharacterFileService());
        string[] sectionIds =
        [
            "profile",
            "progress",
            "rules",
            "build",
            "movement",
            "awakening",
            "spelldefense",
            "skills",
            "attributes",
            "inventory",
            "gear",
            "weapons",
            "weaponaccessories",
            "armors",
            "armormods",
            "cyberwares",
            "vehicles",
            "vehiclemods",
            "spells",
            "powers",
            "complexforms",
            "spirits",
            "sprites",
            "foci",
            "aiprograms",
            "martialarts",
            "metamagics",
            "arts",
            "initiationgrades",
            "critterpowers",
            "mentorspirits",
            "qualities",
            "contacts",
            "relationships",
            "enemies",
            "pets",
            "lifestyles",
            "sources",
            "expenses",
            "calendar",
            "improvements",
            "customdatadirectorynames",
            "karmasummary",
            "conditionmonitor",
            "build-lab"
        ];

        foreach (string fileName in LegacyChummer5FixtureCorpus.FileNames)
        {
            string xml = File.ReadAllText(LegacyChummer5FixtureCorpus.ResolvePath(fileName));
            InMemoryWorkspaceStore store = new();
            WorkspaceService workspaceService = CreateWorkspaceService(
                store,
                fileQueries,
                sectionQueries,
                metadataCommands,
                new Sr4WorkspaceCodec());

            CharacterValidationResult validation = fileQueries.Validate(new CharacterDocument(xml));
            Assert.IsTrue(validation.IsValid, $"{fileName} should remain a valid import fixture.");

            WorkspaceImportResult imported = workspaceService.Import(new WorkspaceImportDocument(
                xml,
                string.Empty,
                WorkspaceDocumentFormat.NativeXml));

            Assert.AreEqual(RulesetDefaults.Sr5, imported.RulesetId, $"{fileName} should import onto the SR5 lane.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(imported.Id.Value), $"{fileName} should create a workspace id.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(imported.Summary.Name), $"{fileName} should retain a character name.");
            Assert.AreEqual("default.xml", XElement.Parse(xml).Element("settings")?.Value,
                $"{fileName} should name the standalone settings used by this fixture corpus.");
            Assert.AreEqual(WorkspacePortabilityCompatibilityStates.CompatibleWithWarnings, imported.Portability?.CompatibilityState);
            Assert.IsTrue(imported.Portability!.Notes.Any(note => note.Code == "missing-settings"
                && note.Severity == WorkspacePortabilityNoteSeverities.Warning));
            CollectionAssert.AreEqual(new[] { "format-review-required" }, imported.Portability.Compatibility?.WarningCodes.ToArray());
            CollectionAssert.AreEqual(Array.Empty<string>(), imported.Portability.Compatibility?.BlockingCodes.ToArray());
            Assert.AreEqual(WorkspacePortabilityLossStates.None, imported.Portability.Loss?.State);
            Assert.IsNotNull(imported.WorkflowDeterministicReceipt, $"{fileName} should emit workflow-state proof on import.");

            foreach (string sectionId in sectionIds)
            {
                object? section = workspaceService.GetSection(imported.Id, sectionId);
                Assert.IsNotNull(section, $"{fileName} should parse section '{sectionId}'.");
            }

            Assert.IsNotNull(workspaceService.GetProfile(imported.Id), $"{fileName} should expose profile data.");
            Assert.IsNotNull(workspaceService.GetProgress(imported.Id), $"{fileName} should expose progress data.");
            Assert.IsNotNull(workspaceService.GetRules(imported.Id), $"{fileName} should expose rules data.");
            Assert.IsNotNull(workspaceService.GetBuild(imported.Id), $"{fileName} should expose build data.");
            Assert.IsNotNull(workspaceService.GetMovement(imported.Id), $"{fileName} should expose movement data.");
            Assert.IsNotNull(workspaceService.GetAwakening(imported.Id), $"{fileName} should expose awakening data.");
            Assert.IsNotNull(workspaceService.GetSkills(imported.Id), $"{fileName} should expose skills data.");

            CommandResult<WorkspaceSaveReceipt> save = workspaceService.Save(imported.Id);
            Assert.IsTrue(save.Success, $"{fileName} should save after import.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(save.Value?.ReceiptId), $"{fileName} save should produce a receipt.");
            Assert.IsNotNull(save.Value?.WorkflowDeterministicReceipt, $"{fileName} save should emit workflow-state proof.");

            CommandResult<WorkspaceDownloadReceipt> download = workspaceService.Download(imported.Id);
            Assert.IsTrue(download.Success, $"{fileName} should download after import.");
            Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, download.Value?.Format, $"{fileName} should remain a .chum5-native document.");
            Assert.IsTrue((download.Value?.DocumentLength ?? 0) > 0, $"{fileName} download should contain payload bytes.");
            Assert.IsNotNull(download.Value?.WorkflowDeterministicReceipt, $"{fileName} download should emit workflow-state proof.");

            CommandResult<WorkspaceExportReceipt> export = workspaceService.Export(imported.Id);
            Assert.IsTrue(export.Success, $"{fileName} should export after import.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(export.Value?.PackageId), $"{fileName} export should produce a portable package id.");
            Assert.IsNotNull(export.Value?.Portability, $"{fileName} export should include portability guidance.");
            Assert.IsNotNull(export.Value?.WorkflowDeterministicReceipt, $"{fileName} export should emit workflow-state proof.");

            Assert.IsTrue(workspaceService.Close(imported.Id), $"{fileName} should close cleanly after roundtrip verification.");
        }
    }

    [TestMethod]
    public void Import_save_download_export_and_section_parse_support_every_checked_in_chummer4_fixture()
    {
        ICharacterFileQueries fileQueries = new XmlCharacterFileQueries(new CharacterFileService());
        ICharacterSectionQueries sectionQueries = new XmlCharacterSectionQueries(new CharacterSectionService());
        ICharacterMetadataCommands metadataCommands = new XmlCharacterMetadataCommands(new CharacterFileService());
        string[] sectionIds =
        [
            "profile",
            "progress",
            "rules",
            "build",
            "movement",
            "awakening",
            "spelldefense",
            "skills",
            "attributes",
            "inventory",
            "gear",
            "weapons",
            "weaponaccessories",
            "armors",
            "armormods",
            "cyberwares",
            "vehicles",
            "vehiclemods",
            "spells",
            "powers",
            "complexforms",
            "spirits",
            "sprites",
            "foci",
            "aiprograms",
            "martialarts",
            "metamagics",
            "arts",
            "initiationgrades",
            "critterpowers",
            "mentorspirits",
            "qualities",
            "contacts",
            "relationships",
            "enemies",
            "pets",
            "lifestyles",
            "sources",
            "expenses",
            "calendar",
            "improvements",
            "customdatadirectorynames",
            "karmasummary",
            "conditionmonitor",
            "build-lab"
        ];

        foreach (string fileName in LegacyChummer4FixtureCorpus.FileNames)
        {
            string xml = File.ReadAllText(LegacyChummer4FixtureCorpus.ResolvePath(fileName));
            InMemoryWorkspaceStore store = new();
            WorkspaceService workspaceService = CreateWorkspaceService(
                store,
                fileQueries,
                sectionQueries,
                metadataCommands,
                new Sr4WorkspaceCodec(fileQueries, sectionQueries, metadataCommands));

            CharacterValidationResult validation = fileQueries.Validate(new CharacterDocument(xml));
            Assert.IsTrue(validation.IsValid, $"{fileName} should remain a valid SR4 import fixture.");

            WorkspaceImportResult imported = workspaceService.Import(new WorkspaceImportDocument(
                xml,
                string.Empty,
                WorkspaceDocumentFormat.NativeXml));

            Assert.AreEqual(RulesetDefaults.Sr4, imported.RulesetId, $"{fileName} should import onto the SR4 lane.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(imported.Id.Value), $"{fileName} should create a workspace id.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(imported.Summary.Name), $"{fileName} should retain a character name.");
            Assert.AreEqual(WorkspacePortabilityCompatibilityStates.Compatible, imported.Portability?.CompatibilityState, $"{fileName} should import as native governed XML.");
            Assert.IsNotNull(imported.WorkflowDeterministicReceipt, $"{fileName} should emit workflow-state proof on import.");

            foreach (string sectionId in sectionIds)
            {
                object? section = workspaceService.GetSection(imported.Id, sectionId);
                Assert.IsNotNull(section, $"{fileName} should parse section '{sectionId}'.");
            }

            CharacterRulesSection? rules = workspaceService.GetRules(imported.Id);
            CharacterBuildSection? build = workspaceService.GetBuild(imported.Id);
            CharacterAttributesSection? attributes = workspaceService.GetSection(imported.Id, "attributes") as CharacterAttributesSection;
            CharacterSkillsSection? skills = workspaceService.GetSkills(imported.Id);
            CharacterInventorySection? inventory = workspaceService.GetSection(imported.Id, "inventory") as CharacterInventorySection;
            BuildLabConceptIntakeProjection? buildLab = workspaceService.GetSection(imported.Id, "build-lab") as BuildLabConceptIntakeProjection;

            Assert.IsNotNull(rules, $"{fileName} should expose SR4 rules data.");
            Assert.AreEqual("SR4", rules!.GameEdition, $"{fileName} should preserve the SR4 game-edition marker.");
            Assert.IsNotNull(build, $"{fileName} should expose SR4 build data.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(build!.BuildMethod), $"{fileName} should preserve a build method.");
            Assert.IsNotNull(attributes, $"{fileName} should expose SR4 attribute data.");
            Assert.IsTrue(attributes!.Count > 0, $"{fileName} should keep populated SR4 attributes.");
            Assert.IsNotNull(skills, $"{fileName} should expose SR4 skill data.");
            Assert.IsTrue(skills!.Count > 0, $"{fileName} should keep populated SR4 skills.");
            Assert.IsNotNull(inventory, $"{fileName} should expose SR4 inventory data.");
            Assert.IsTrue(inventory!.WeaponCount + inventory.GearCount + inventory.ArmorCount + inventory.CyberwareCount + inventory.VehicleCount > 0, $"{fileName} should keep populated SR4 inventory.");
            Assert.IsNotNull(buildLab, $"{fileName} should expose SR4 Build Lab data.");
            Assert.AreEqual(RulesetDefaults.Sr4, buildLab!.RulesetId, $"{fileName} should keep the SR4 Build Lab projection.");

            CommandResult<WorkspaceSaveReceipt> save = workspaceService.Save(imported.Id);
            Assert.IsTrue(save.Success, $"{fileName} should save after import.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(save.Value?.ReceiptId), $"{fileName} save should emit a deterministic receipt id.");
            Assert.IsNotNull(save.Value?.WorkflowDeterministicReceipt, $"{fileName} save should emit workflow-state proof.");
            CommandResult<WorkspaceDownloadReceipt> download = workspaceService.Download(imported.Id);
            Assert.IsTrue(download.Success, $"{fileName} should download after import.");
            Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, download.Value?.Format, $"{fileName} should remain a .chum4-native document.");
            StringAssert.EndsWith(download.Value?.FileName ?? string.Empty, ".chum4");
            Assert.IsNotNull(download.Value?.WorkflowDeterministicReceipt, $"{fileName} download should emit workflow-state proof.");
            CommandResult<WorkspaceExportReceipt> export = workspaceService.Export(imported.Id);
            Assert.IsTrue(export.Success, $"{fileName} should export after import.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(export.Value?.PackageId), $"{fileName} export should produce a portable package id.");
            Assert.IsNotNull(export.Value?.WorkflowDeterministicReceipt, $"{fileName} export should emit workflow-state proof.");

            Assert.IsTrue(workspaceService.Close(imported.Id), $"{fileName} should close cleanly after roundtrip verification.");
        }
    }

    [TestMethod]
    public void Import_detects_sr4_ruleset_from_starter_fixture_when_ruleset_id_is_blank()
    {
        const string xml = "<character><name>Starter Shadow</name><alias>Starter</alias><metatype>Human</metatype><buildmethod>Priority</buildmethod><createdversion>4.0</createdversion><appversion>4.0</appversion><karma>0</karma><nuyen>5000</nuyen><created>True</created><gameedition>SR4</gameedition></character>";

        IWorkspaceStore store = new InMemoryWorkspaceStore();
        ICharacterFileQueries fileQueries = new XmlCharacterFileQueries(new CharacterFileService());
        ICharacterSectionQueries sectionQueries = new XmlCharacterSectionQueries(new CharacterSectionService());
        ICharacterMetadataCommands metadataCommands = new XmlCharacterMetadataCommands(new CharacterFileService());
        WorkspaceService workspaceService = CreateWorkspaceService(
            store,
            fileQueries,
            sectionQueries,
            metadataCommands,
            new Sr4WorkspaceCodec());

        WorkspaceImportResult imported = workspaceService.Import(new WorkspaceImportDocument(
            xml,
            string.Empty,
            WorkspaceDocumentFormat.NativeXml));

        Assert.AreEqual("sr4", imported.RulesetId);
        Assert.AreEqual("Starter Shadow", imported.Summary.Name);
        CharacterRulesSection? rules = workspaceService.GetRules(imported.Id);
        Assert.IsNotNull(rules);
        Assert.AreEqual("SR4", rules.GameEdition);
    }

    [TestMethod]
    public void Import_requires_explicit_or_detectable_ruleset()
    {
        IWorkspaceStore store = new InMemoryWorkspaceStore();
        ICharacterFileQueries fileQueries = new XmlCharacterFileQueries(new CharacterFileService());
        ICharacterSectionQueries sectionQueries = new XmlCharacterSectionQueries(new CharacterSectionService());
        ICharacterMetadataCommands metadataCommands = new XmlCharacterMetadataCommands(new CharacterFileService());
        WorkspaceService workspaceService = CreateWorkspaceService(store, fileQueries, sectionQueries, metadataCommands);

        InvalidOperationException ex = Assert.ThrowsExactly<InvalidOperationException>(() => workspaceService.Import(
            new WorkspaceImportDocument(
                "<character><name>No Ruleset</name></character>",
                string.Empty,
                WorkspaceDocumentFormat.NativeXml)));

        Assert.AreEqual("Workspace ruleset is required or must be detectable from import content.", ex.Message);
    }

    [TestMethod]
    public void List_honors_maxCount_parameter()
    {
        const string xmlTemplate = "<character><name>{0}</name><alias>{0}</alias><metatype>Human</metatype><buildmethod>Priority</buildmethod><createdversion>1.0</createdversion><appversion>1.0</appversion><karma>0</karma><nuyen>0</nuyen><created>True</created></character>";
        IWorkspaceStore store = new InMemoryWorkspaceStore();
        ICharacterFileQueries fileQueries = new XmlCharacterFileQueries(new CharacterFileService());
        ICharacterSectionQueries sectionQueries = new XmlCharacterSectionQueries(new CharacterSectionService());
        ICharacterMetadataCommands metadataCommands = new XmlCharacterMetadataCommands(new CharacterFileService());
        WorkspaceService workspaceService = CreateWorkspaceService(store, fileQueries, sectionQueries, metadataCommands);

        workspaceService.Import(new WorkspaceImportDocument(string.Format(xmlTemplate, "One"), RulesetDefaults.Sr5, WorkspaceDocumentFormat.NativeXml));
        workspaceService.Import(new WorkspaceImportDocument(string.Format(xmlTemplate, "Two"), RulesetDefaults.Sr5, WorkspaceDocumentFormat.NativeXml));
        workspaceService.Import(new WorkspaceImportDocument(string.Format(xmlTemplate, "Three"), RulesetDefaults.Sr5, WorkspaceDocumentFormat.NativeXml));

        IReadOnlyList<WorkspaceListItem> fullList = workspaceService.List();
        IReadOnlyList<WorkspaceListItem> cappedList = workspaceService.List(maxCount: 2);

        Assert.HasCount(3, fullList);
        Assert.HasCount(2, cappedList);
        Assert.IsTrue(cappedList.All(item => fullList.Any(full => string.Equals(full.Id.Value, item.Id.Value, StringComparison.Ordinal))));
    }

    [TestMethod]
    public void GetSummary_uses_codec_defaults_when_document_envelope_metadata_is_incomplete()
    {
        InMemoryWorkspaceStore store = new();
        CharacterWorkspaceId id = store.Create(new WorkspaceDocument(
            PayloadEnvelope: new WorkspacePayloadEnvelope(
                RulesetId: "sr6",
                SchemaVersion: 0,
                PayloadKind: string.Empty,
                Payload: "<codec-payload/>"),
            Format: WorkspaceDocumentFormat.NativeXml));
        RecordingWorkspaceCodec codec = new();
        WorkspaceService workspaceService = new(store, new RulesetWorkspaceCodecResolver([codec]), new WorkspaceImportRulesetDetector());

        CharacterFileSummary? summary = workspaceService.GetSummary(id);

        Assert.IsNotNull(summary);
        Assert.IsNotNull(codec.LastSummaryEnvelope);
        Assert.AreEqual("sr6", codec.LastSummaryEnvelope.RulesetId);
        Assert.AreEqual(7, codec.LastSummaryEnvelope.SchemaVersion);
        Assert.AreEqual("sr6/custom-payload", codec.LastSummaryEnvelope.PayloadKind);
        Assert.AreEqual("<codec-payload/>", codec.LastSummaryEnvelope.Payload);
    }

    [TestMethod]
    public void Download_delegates_file_shape_to_ruleset_codec()
    {
        InMemoryWorkspaceStore store = new();
        CharacterWorkspaceId id = store.Create(new WorkspaceDocument(
            PayloadEnvelope: new WorkspacePayloadEnvelope(
                RulesetId: "sr6",
                SchemaVersion: 0,
                PayloadKind: string.Empty,
                Payload: "<codec-download/>"),
            Format: WorkspaceDocumentFormat.NativeXml));
        RecordingWorkspaceCodec codec = new();
        WorkspaceService workspaceService = new(store, new RulesetWorkspaceCodecResolver([codec]), new WorkspaceImportRulesetDetector());

        CommandResult<WorkspaceDownloadReceipt> result = workspaceService.Download(id);

        Assert.IsTrue(result.Success);
        Assert.IsNotNull(result.Value);
        Assert.IsNotNull(codec.LastDownloadEnvelope);
        Assert.AreEqual("codec-export.sr6pkg", result.Value.FileName);
        Assert.AreEqual("sr6", result.Value.RulesetId);
        Assert.AreEqual(7, codec.LastDownloadEnvelope.SchemaVersion);
        Assert.AreEqual("sr6/custom-payload", codec.LastDownloadEnvelope.PayloadKind);
        Assert.AreEqual(16, result.Value.DocumentLength);
    }

    [TestMethod]
    [DataRow("Contact", true, true)]
    [DataRow("contact", true, false)]
    [DataRow(" CONTACT ", true, true)]
    [DataRow("", true, false)]
    [DataRow("", false, true)]
    public void Sr5_export_contacts_match_live_sections_and_preserve_native_xml(
        string contactType, bool includeType, bool linked)
    {
        const string contactId = "e75564a5-62c2-42de-9f2d-54f8d268b701";
        string typeField = includeType ? $"<type>{contactType}</type>" : string.Empty;
        string linkFields = linked ? """
            <file>private/runner.chum5</file><relative>../runner.chum5</relative>
            <chummercomplete><linkedcharacter><name>Linked Fixer</name><displayname>Runner snapshot</displayname>
              <metatype>Elf</metatype><gender>Female</gender><age>32</age>
            </linkedcharacter></chummercomplete>
            """ : string.Empty;
        string contacts = $$"""
            <contacts>
              <contact>{{typeField}}<guid>{{contactId}}</guid><name>Saved Fixer</name><role>Fixer</role>
                <location>Seattle</location><connection>4</connection><loyalty>3</loyalty>
                <notes>Private &amp; stable</notes><extra>Custom handle</extra>
                <metatype>Human</metatype><sex>Male</sex><age>40</age><contacttype>Shadow Service</contacttype>
                <preferredpayment>Favors</preferredpayment><hobbiesvice>Chess</hobbiesvice>
                <personallife>Family</personallife><groupname>Street network</groupname>
                <group>False</group><free>True</free><family>True</family><blackmail>False</blackmail>
                {{linkFields}}
                <vendor:opaque xmlns:vendor="urn:test:contacts">keep native relationship state</vendor:opaque>
              </contact>
              <contact><type>eNeMy</type><guid>enemy-id</guid><name>Enemy</name><notes>Enemy-only notes</notes></contact>
              <contact><type> pEt </type><guid>pet-id</guid><name>Pet</name><notes>Pet-only notes</notes></contact>
              <contact><type>Unknown</type><guid>unknown-id</guid><name>Unknown relationship</name></contact>
            </contacts>
            """;
        string xml = PortableRoundTripXml(RulesetDefaults.Sr5)
            .Replace("</character>", contacts + "</character>", StringComparison.Ordinal);
        var sections = new CharacterSectionService();
        CharacterContactsSection expected = sections.ParseContacts(xml);
        Assert.AreEqual(1, expected.Count);
        WorkspaceService service = CreatePortableRoundTripService();
        WorkspaceImportResult imported = service.Import(new WorkspaceImportDocument(xml, RulesetDefaults.Sr5));
        WorkspaceDocumentSnapshot before = service.GetWorkspace(imported.Id).Value!;

        CommandResult<WorkspaceExportReceipt> result = service.Export(imported.Id);

        Assert.IsTrue(result.Success);
        Assert.IsNotNull(result.Value);
        DataExportBundle bundle = JsonSerializer.Deserialize<DataExportBundle>(
            Convert.FromBase64String(result.Value.ContentBase64))!;
        Assert.IsNotNull(bundle.Contacts);
        Assert.AreEqual(1, bundle.Contacts.Count);
        Assert.HasCount(1, bundle.Contacts.Contacts);
        CharacterContactSummary contact = bundle.Contacts.Contacts.Single();
        Assert.AreEqual(expected.Contacts.Single(), contact);
        Assert.AreEqual(contactId, contact.Guid);
        Assert.AreEqual("Private & stable", contact.Notes);
        Assert.AreEqual("Custom handle", contact.CustomName);
        Assert.AreEqual(4, contact.Connection);
        Assert.AreEqual(3, contact.Loyalty);
        Assert.AreEqual(linked ? "Linked Fixer" : "Saved Fixer", contact.Name);
        Assert.AreEqual(linked ? "Elf" : "Human", contact.Metatype);
        Assert.AreEqual(linked ? "Female" : "Male", contact.Gender);
        Assert.AreEqual(linked ? "32" : "40", contact.Age);
        Assert.IsNotNull(contact.LinkedCharacter);
        Assert.AreEqual(linked, contact.LinkedCharacter.IsLinked);
        Assert.AreEqual(linked, contact.LinkedCharacter.IdentityResolved);
        Assert.AreEqual(linked ? "Runner snapshot" : string.Empty, contact.LinkedCharacter.DisplayName);
        Assert.AreEqual(linked ? "private/runner.chum5" : string.Empty, contact.LinkedCharacter.FileName);
        Assert.AreEqual(linked ? "../runner.chum5" : string.Empty, contact.LinkedCharacter.RelativeFileName);
        if (linked)
        {
            Assert.IsFalse(contact.IdentityEditable);
        }

        Assert.IsNotNull(bundle.NativeWorkspace);
        Assert.AreEqual(before.Document.PayloadEnvelope, bundle.NativeWorkspace);
        Assert.AreEqual(xml, bundle.NativeWorkspace.Payload);
        WorkspaceDocumentSnapshot after = service.GetWorkspace(imported.Id).Value!;
        Assert.AreEqual(before.Document.PayloadEnvelope, after.Document.PayloadEnvelope);
        Assert.AreEqual(before.ContentRevision, after.ContentRevision);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("<contacts/>")]
    [DataRow("<contacts><contact><type>Enemy</type><name>Enemy</name></contact><contact><type>Pet</type><name>Pet</name></contact></contacts>")]
    public void Sr5_export_has_an_empty_contacts_section_without_contact_records(string contacts)
    {
        string xml = PortableRoundTripXml(RulesetDefaults.Sr5)
            .Replace("</character>", contacts + "</character>", StringComparison.Ordinal);
        Sr5WorkspaceCodec codec = new(
            new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlCharacterSectionQueries(new CharacterSectionService()),
            new XmlCharacterMetadataCommands(new CharacterFileService()));

        DataExportBundle bundle = codec.BuildExportBundle(
            new WorkspacePayloadEnvelope(RulesetDefaults.Sr5, Sr5WorkspaceCodec.SchemaVersion, Sr5WorkspaceCodec.Sr5PayloadKind, xml));

        Assert.IsNotNull(bundle.Contacts);
        Assert.AreEqual(0, bundle.Contacts.Count);
        Assert.HasCount(0, bundle.Contacts.Contacts);
    }

    [TestMethod]
    public void Export_stops_before_building_sections_when_the_resolved_codec_rejects_the_payload()
    {
        InMemoryWorkspaceStore store = new();
        CharacterWorkspaceId id = store.Create(new WorkspaceDocument(
            PayloadEnvelope: new WorkspacePayloadEnvelope(
                RulesetId: "sr6",
                SchemaVersion: 0,
                PayloadKind: string.Empty,
                Payload: "<invalid-export/>"),
            Format: WorkspaceDocumentFormat.NativeXml));
        RecordingWorkspaceCodec codec = new();
        WorkspaceService service = new(store, new RulesetWorkspaceCodecResolver([codec]), new WorkspaceImportRulesetDetector());

        CommandResult<WorkspaceExportReceipt> result = service.Export(id);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(WorkspaceOperationOutcome.Corrupt, result.OperationOutcome);
        Assert.IsNull(result.Value);
        Assert.IsNotNull(codec.LastValidationEnvelope);
        Assert.AreEqual("<invalid-export/>", codec.LastValidationEnvelope.Payload);
        Assert.IsNull(codec.LastExportEnvelope);
    }

    [TestMethod]
    public void Export_builds_receipt_from_ruleset_codec_sections()
    {
        InMemoryWorkspaceStore store = new();
        CharacterWorkspaceId id = store.Create(new WorkspaceDocument(
            PayloadEnvelope: new WorkspacePayloadEnvelope(
                RulesetId: "sr6",
                SchemaVersion: 0,
                PayloadKind: string.Empty,
                Payload: "<codec-export/>"),
            Format: WorkspaceDocumentFormat.NativeXml));
        RecordingWorkspaceCodec codec = new();
        WorkspaceService workspaceService = new(store, new RulesetWorkspaceCodecResolver([codec]), new WorkspaceImportRulesetDetector());

        CommandResult<WorkspaceExportReceipt> result = workspaceService.Export(id);

        Assert.IsTrue(result.Success);
        Assert.IsNotNull(result.Value);
        Assert.IsNotNull(codec.LastExportEnvelope);
        Assert.AreEqual(codec.LastExportEnvelope, codec.LastValidationEnvelope);
        Assert.AreEqual("sr6", codec.LastExportEnvelope.RulesetId);
        Assert.AreEqual(7, codec.LastExportEnvelope.SchemaVersion);
        Assert.AreEqual("sr6/custom-payload", codec.LastExportEnvelope.PayloadKind);
        Assert.AreEqual("Codec Runner-export.json", result.Value.FileName);
        Assert.AreEqual(WorkspaceDocumentFormat.Json, result.Value.Format);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.Value.PackageId));
        Assert.AreEqual(WorkspacePortabilityFormatIds.PortableDossierV1, result.Value.Portability?.FormatId);
        Assert.AreEqual(WorkspacePortabilityCompatibilityStates.Compatible, result.Value.Portability?.CompatibilityState);
        Assert.AreEqual(WorkspacePortabilityOutputKinds.PortableDossier, result.Value.Portability?.OutputKind);
        Assert.AreEqual(WorkspacePortabilityLossStates.None, result.Value.Portability?.Loss?.State);
        Assert.AreEqual(result.Value.PackageId, result.Value.Portability?.Provenance?.ReceiptId);
        Assert.AreEqual(WorkspacePortabilityRevocationStates.Revocable, result.Value.Portability?.Revocation?.State);
        Assert.AreEqual("workspace-portability:portable-dossier", result.Value.Portability?.Revocation?.FamilyId);
        CollectionAssert.AreEqual(new[] { id.Value }, result.Value.Portability?.Revocation?.SupersedesArtifactIds?.ToArray());
        Assert.AreEqual(2, result.Value.Portability?.Lineage?.Count);
        Assert.AreEqual(5, result.Value.Portability?.RelatedOutputs?.Count);
        string packageId = result.Value.PackageId;
        CollectionAssert.AreEquivalent(
            new[]
            {
                WorkspacePortabilityOutputKinds.PortableDossier,
                WorkspacePortabilityOutputKinds.CampaignBundle,
                WorkspacePortabilityOutputKinds.ReplayTimeline,
                WorkspacePortabilityOutputKinds.SessionRecap,
                WorkspacePortabilityOutputKinds.ExternalExchange
            },
            result.Value.Portability?.RelatedOutputs?.Select(static output => output.OutputKind).ToArray());
        Assert.IsTrue(
            result.Value.Portability?.RelatedOutputs?.Any(static output => output.OutputKind == WorkspacePortabilityOutputKinds.PortableDossier
                && string.Equals(output.Provenance.SourceArtifactId, output.Lineage[0].ArtifactId, StringComparison.Ordinal)
                && string.Equals(output.Provenance.SourceFormatId, WorkspacePortabilityFormatIds.NativeWorkspaceXmlV1, StringComparison.Ordinal)
                && string.Equals(output.Lineage[2].FormatId, WorkspacePortabilityFormatIds.PortableDossierV1, StringComparison.Ordinal)) == true);
        Assert.IsTrue(
            result.Value.Portability?.RelatedOutputs?.Where(static output => output.OutputKind != WorkspacePortabilityOutputKinds.PortableDossier)
                .All(output =>
                    string.Equals(output.Provenance.SourceArtifactId, packageId, StringComparison.Ordinal)
                    && string.Equals(output.Provenance.SourceFormatId, WorkspacePortabilityFormatIds.PortableDossierV1, StringComparison.Ordinal)
                    && string.Equals(output.Lineage[1].ArtifactId, packageId, StringComparison.Ordinal)) == true);
        Assert.IsTrue(
            result.Value.Portability?.RelatedOutputs?.All(static output => output.Lineage.Count == 3
                && output.Compatibility.State == WorkspacePortabilityCompatibilityStates.Compatible
                && output.Loss.State == WorkspacePortabilityLossStates.None
                && output.Provenance.ReceiptId.Length > 0
                && output.PortabilityEnvelope.SupportedExchangeModes.Count > 0
                && output.Revocation.State == WorkspacePortabilityRevocationStates.Revocable
                && string.Equals(output.Revocation.Scope, "governed-replace", StringComparison.Ordinal)) == true);
        Assert.IsTrue(
            result.Value.Portability?.RelatedOutputs?.Any(static output => output.OutputKind == WorkspacePortabilityOutputKinds.CampaignBundle
                && string.Equals(output.WorkflowId, "workflow.campaign.bundle", StringComparison.Ordinal)
                && string.Equals(output.Lineage[2].FormatId, WorkspacePortabilityFormatIds.CampaignBundleV1, StringComparison.Ordinal)
                && string.Equals(output.Revocation.FamilyId, "workspace-portability:campaign-bundle", StringComparison.Ordinal)
                && output.Summary.Contains("Campaign federation", StringComparison.Ordinal)) == true);
        Assert.IsTrue(
            result.Value.Portability?.RelatedOutputs?.Any(static output => output.OutputKind == WorkspacePortabilityOutputKinds.ReplayTimeline
                && string.Equals(output.WorkflowId, "workflow.replay.timeline", StringComparison.Ordinal)
                && string.Equals(output.Lineage[2].FormatId, WorkspacePortabilityFormatIds.ReplayTimelineV1, StringComparison.Ordinal)
                && output.PortabilityEnvelope.SupportedExchangeModes.SequenceEqual(
                    new[] { WorkspacePortabilityExchangeModes.InspectOnly, WorkspacePortabilityExchangeModes.Merge })) == true);
        Assert.IsTrue(
            result.Value.Portability?.RelatedOutputs?.Any(static output => output.OutputKind == WorkspacePortabilityOutputKinds.SessionRecap
                && string.Equals(output.WorkflowId, "workflow.recap.session", StringComparison.Ordinal)
                && string.Equals(output.Lineage[2].FormatId, WorkspacePortabilityFormatIds.SessionRecapV1, StringComparison.Ordinal)
                && output.Summary.Contains("Session recap", StringComparison.Ordinal)) == true);
        Assert.IsTrue(
            result.Value.Portability?.RelatedOutputs?.Any(static output => output.OutputKind == WorkspacePortabilityOutputKinds.ExternalExchange
                && string.Equals(output.WorkflowId, "workflow.exchange.external", StringComparison.Ordinal)
                && string.Equals(output.Lineage[2].FormatId, WorkspacePortabilityFormatIds.ExternalExchangeV1, StringComparison.Ordinal)
                && output.Summary.Contains("External exchange", StringComparison.Ordinal)) == true);
        StringAssert.Contains(result.Value.Portability?.ReceiptSummary ?? string.Empty, "Portable export is ready");
        StringAssert.Contains(result.Value.Portability?.ProvenanceSummary ?? string.Empty, id.Value);
        string payload = Encoding.UTF8.GetString(Convert.FromBase64String(result.Value.ContentBase64));
        StringAssert.Contains(payload, "\"Name\": \"Codec Runner\"");
        StringAssert.Contains(payload, "\"Reaction\"");
        StringAssert.Contains(payload, "\"Fixer\"");
    }

    [TestMethod]
    public void Export_marks_bounded_loss_when_portable_sections_are_missing()
    {
        InMemoryWorkspaceStore store = new();
        CharacterWorkspaceId id = store.Create(new WorkspaceDocument(
            PayloadEnvelope: new WorkspacePayloadEnvelope(
                RulesetId: "sr6",
                SchemaVersion: 0,
                PayloadKind: string.Empty,
                Payload: "<codec-export/>"),
            Format: WorkspaceDocumentFormat.NativeXml));
        RecordingWorkspaceCodec codec = new(includeContacts: false);
        WorkspaceService workspaceService = new(store, new RulesetWorkspaceCodecResolver([codec]), new WorkspaceImportRulesetDetector());

        CommandResult<WorkspaceExportReceipt> result = workspaceService.Export(id);

        Assert.IsTrue(result.Success);
        Assert.IsNotNull(result.Value?.Portability);
        Assert.IsNotNull(codec.LastExportEnvelope);
        Assert.AreEqual(codec.LastExportEnvelope, codec.LastValidationEnvelope);
        Assert.AreEqual(WorkspacePortabilityCompatibilityStates.CompatibleWithWarnings, result.Value.Portability.CompatibilityState);
        Assert.AreEqual(WorkspacePortabilityLossStates.BoundedLoss, result.Value.Portability.Loss?.State);
        CollectionAssert.AreEqual(new[] { "contacts" }, result.Value.Portability.Loss?.AffectedSections?.ToArray());
        CollectionAssert.AreEqual(new[] { "missing-sections" }, result.Value.Portability.Compatibility?.WarningCodes?.ToArray());
        StringAssert.Contains(result.Value.Portability.PortabilityEnvelope?.Summary ?? string.Empty, "Inspect-first dossier portability");
        Assert.IsTrue(
            result.Value.Portability.RelatedOutputs?.All(static output =>
                output.Compatibility.State == WorkspacePortabilityCompatibilityStates.CompatibleWithWarnings
                && output.Loss.State == WorkspacePortabilityLossStates.BoundedLoss
                && output.Loss.AffectedSections.SequenceEqual(new[] { "contacts" })
                && output.Revocation.State == WorkspacePortabilityRevocationStates.Revocable) == true);
    }

    [TestMethod]
    public void GetSection_rebinds_workspace_id_for_build_lab_projection_from_codec()
    {
        InMemoryWorkspaceStore store = new();
        CharacterWorkspaceId id = store.Create(new WorkspaceDocument(
            PayloadEnvelope: new WorkspacePayloadEnvelope(
                RulesetId: "sr6",
                SchemaVersion: 0,
                PayloadKind: string.Empty,
                Payload: "<codec-build-lab/>"),
            Format: WorkspaceDocumentFormat.NativeXml));
        RecordingWorkspaceCodec codec = new();
        WorkspaceService workspaceService = new(store, new RulesetWorkspaceCodecResolver([codec]), new WorkspaceImportRulesetDetector());

        BuildLabConceptIntakeProjection? projection = workspaceService.GetSection(id, "build-lab") as BuildLabConceptIntakeProjection;

        Assert.IsNotNull(projection);
        Assert.AreEqual(id.Value, projection.WorkspaceId);
        Assert.AreEqual("workflow.build-lab", projection.WorkflowId);
        Assert.AreEqual("Codec Runner Build Lab Intake", projection.Title);
    }

    [TestMethod]
    public void Sr4_and_sr6_codecs_expose_build_lab_sections()
    {
        const string xml = "<character><name>Codec Runner</name><alias>Runner</alias><metatype>Human</metatype><buildmethod>Priority</buildmethod><createdversion>1.0</createdversion><appversion>1.0</appversion><karma>0</karma><nuyen>0</nuyen><created>True</created></character>";
        WorkspacePayloadEnvelope sr4Envelope = new(RulesetDefaults.Sr4, 1, Sr4WorkspaceCodec.Sr4PayloadKind, xml);
        WorkspacePayloadEnvelope sr6Envelope = new(RulesetDefaults.Sr6, 1, Sr6WorkspaceCodec.Sr6PayloadKind, xml);

        BuildLabConceptIntakeProjection? sr4Projection = new Sr4WorkspaceCodec().ParseSection("build-lab", sr4Envelope) as BuildLabConceptIntakeProjection;
        BuildLabConceptIntakeProjection? sr6Projection = CreateSr6WorkspaceCodec().ParseSection("build-lab", sr6Envelope) as BuildLabConceptIntakeProjection;

        Assert.IsNotNull(sr4Projection);
        Assert.IsNotNull(sr6Projection);
        Assert.AreEqual("sr4", sr4Projection.RulesetId);
        Assert.AreEqual("sr6", sr6Projection.RulesetId);
        Assert.IsTrue(sr4Projection.Variants.Count > 0);
        Assert.IsTrue(sr6Projection.Variants.Count > 0);
    }

    [TestMethod]
    public void Missing_workspace_operations_return_null_or_not_found_results()
    {
        TrackingWorkspaceStore store = new();
        WorkspaceService workspaceService = new(
            store,
            new RulesetWorkspaceCodecResolver([new RecordingWorkspaceCodec()]),
            new WorkspaceImportRulesetDetector());
        CharacterWorkspaceId missingId = new("missing-workspace");

        Assert.IsNull(workspaceService.GetSection(missingId, "profile"));
        Assert.IsNull(workspaceService.GetSummary(missingId));
        Assert.IsNull(workspaceService.Validate(missingId));
        Assert.IsNull(workspaceService.GetProfile(missingId));
        Assert.IsNull(workspaceService.GetProgress(missingId));
        Assert.IsNull(workspaceService.GetSkills(missingId));
        Assert.IsNull(workspaceService.GetRules(missingId));
        Assert.IsNull(workspaceService.GetBuild(missingId));
        Assert.IsNull(workspaceService.GetMovement(missingId));
        Assert.IsNull(workspaceService.GetAwakening(missingId));

        CommandResult<CharacterProfileSection> update = workspaceService.UpdateMetadata(missingId, new UpdateWorkspaceMetadata("Name", "Alias", "Notes"));
        CommandResult<WorkspaceSaveReceipt> save = workspaceService.Save(missingId);
        CommandResult<WorkspaceDownloadReceipt> download = workspaceService.Download(missingId);
        CommandResult<WorkspaceExportReceipt> export = workspaceService.Export(missingId);
        CommandResult<WorkspacePrintReceipt> print = workspaceService.Print(missingId);

        Assert.IsFalse(update.Success);
        Assert.AreEqual("Workspace not found.", update.Error);
        Assert.IsFalse(save.Success);
        Assert.AreEqual("Workspace not found.", save.Error);
        Assert.IsFalse(download.Success);
        Assert.AreEqual("Workspace not found.", download.Error);
        Assert.IsFalse(export.Success);
        Assert.AreEqual("Workspace not found.", export.Error);
        Assert.IsFalse(print.Success);
        Assert.AreEqual("Workspace not found.", print.Error);
        Assert.IsFalse(workspaceService.Close(missingId));
    }

    [TestMethod]
    public void Validate_rejects_well_formed_xml_that_the_canonical_ruleset_cannot_open()
    {
        InMemoryWorkspaceStore store = new();
        CharacterWorkspaceId id = store.Create(new WorkspaceDocument(
            "<character><name>Syntax Only</name></character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml));
        WorkspaceService workspaceService = CreateWorkspaceService(
            store,
            new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlCharacterSectionQueries(new CharacterSectionService()),
            new XmlCharacterMetadataCommands(new CharacterFileService()));

        CharacterValidationResult? validation = workspaceService.Validate(id);

        Assert.IsNotNull(validation);
        Assert.IsFalse(validation.IsValid);
        Assert.IsGreaterThan(0, validation.Issues.Count);
    }

    [DataTestMethod]
    [DataRow("schema")]
    [DataRow("ruleset")]
    [DataRow("payload-kind")]
    public void Validate_rejects_valid_syntax_with_noncanonical_envelope(string invalidField)
    {
        WorkspaceDocument baseline = new(
            "<character><name>Envelope Runner</name><alias>ENVELOPE</alias><metatype>Human</metatype><buildmethod>Priority</buildmethod><createdversion>1.0</createdversion><appversion>1.0</appversion><karma>0</karma><nuyen>0</nuyen><created>True</created></character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml);
        WorkspaceDocument invalid = invalidField switch
        {
            "schema" => baseline with
            {
                State = baseline.State with { SchemaVersion = baseline.SchemaVersion + 1 }
            },
            "ruleset" => baseline with
            {
                State = baseline.State with { RulesetId = "sr999" }
            },
            "payload-kind" => baseline with
            {
                State = baseline.State with { PayloadKind = "sr5/not-canonical" }
            },
            _ => throw new ArgumentOutOfRangeException(nameof(invalidField))
        };
        InMemoryWorkspaceStore store = new();
        CharacterWorkspaceId id = store.Create(invalid);
        WorkspaceService workspaceService = CreateWorkspaceService(
            store,
            new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlCharacterSectionQueries(new CharacterSectionService()),
            new XmlCharacterMetadataCommands(new CharacterFileService()));

        CharacterValidationResult? validation = workspaceService.Validate(id);

        Assert.IsNotNull(validation);
        Assert.IsFalse(validation.IsValid);
        Assert.IsGreaterThan(0, validation.Issues.Count);
    }

    [TestMethod]
    public void UpdateMetadata_returns_error_when_codec_does_not_return_profile_section()
    {
        InMemoryWorkspaceStore store = new();
        CharacterWorkspaceId id = store.Create(new WorkspaceDocument(
            PayloadEnvelope: new WorkspacePayloadEnvelope(
                RulesetId: "sr6",
                SchemaVersion: 1,
                PayloadKind: "sr6/custom-payload",
                Payload: "<codec-update/>"),
            Format: WorkspaceDocumentFormat.NativeXml));
        WorkspaceService workspaceService = new(
            store,
            new RulesetWorkspaceCodecResolver([new ProfilelessUpdateWorkspaceCodec()]),
            new WorkspaceImportRulesetDetector());

        CommandResult<CharacterProfileSection> result = workspaceService.UpdateMetadata(
            id,
            new UpdateWorkspaceMetadata("Updated", "Alias", "Notes"));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Profile section was not available after metadata update.", result.Error);
    }

    [TestMethod]
    public void List_skips_missing_entries_uses_fallback_summary_and_treats_nonpositive_max_as_unbounded()
    {
        ListWorkspaceStore store = new();
        CharacterWorkspaceId goodId = new("good-workspace");
        CharacterWorkspaceId badId = new("bad-workspace");
        CharacterWorkspaceId missingId = new("missing-workspace");

        store.Seed(goodId, new WorkspaceDocument(
            PayloadEnvelope: new WorkspacePayloadEnvelope("sr6", 1, "sr6/custom-payload", "<good/>"),
            Format: WorkspaceDocumentFormat.NativeXml));
        store.Seed(badId, new WorkspaceDocument(
            PayloadEnvelope: new WorkspacePayloadEnvelope("sr6", 1, "sr6/custom-payload", "<bad/>"),
            Format: WorkspaceDocumentFormat.NativeXml));
        store.SeedMissing(missingId);

        WorkspaceService workspaceService = new(
            store,
            new RulesetWorkspaceCodecResolver([new FlakySummaryWorkspaceCodec()]),
            new WorkspaceImportRulesetDetector());

        IReadOnlyList<WorkspaceListItem> zeroList = workspaceService.List(maxCount: 0);
        IReadOnlyList<WorkspaceListItem> negativeList = workspaceService.List(maxCount: -5);

        Assert.HasCount(2, zeroList);
        Assert.HasCount(2, negativeList);
        Assert.IsFalse(zeroList.Any(item => string.Equals(item.Id.Value, missingId.Value, StringComparison.Ordinal)));
        Assert.AreEqual("Codec Runner", zeroList.Single(item => string.Equals(item.Id.Value, goodId.Value, StringComparison.Ordinal)).Summary.Name);
        Assert.AreEqual($"Workspace {badId.Value}", zeroList.Single(item => string.Equals(item.Id.Value, badId.Value, StringComparison.Ordinal)).Summary.Name);
    }

    private sealed class TrackingWorkspaceStore : IWorkspaceStore
    {
        private readonly InMemoryWorkspaceStore _inner = new();

        public int CreateCallCount { get; private set; }

        public int GetCallCount { get; private set; }

        public OwnerScope? LastCreateOwner { get; private set; }

        public WorkspaceStoreMutationResult CreateWorkspaceDocument(WorkspaceDocument document)
        {
            CreateCallCount++;
            LastCreateOwner = null;
            return _inner.CreateWorkspaceDocument(document);
        }

        public WorkspaceStoreMutationResult CreateWorkspaceDocument(OwnerScope owner, WorkspaceDocument document)
        {
            CreateCallCount++;
            LastCreateOwner = owner;
            return _inner.CreateWorkspaceDocument(owner, document);
        }

        public WorkspaceStoreMutationResult CreateWorkspaceDocument(
            CharacterWorkspaceId id,
            WorkspaceDocument document)
        {
            CreateCallCount++;
            LastCreateOwner = null;
            return _inner.CreateWorkspaceDocument(id, document);
        }

        public WorkspaceStoreMutationResult CreateWorkspaceDocument(
            OwnerScope owner,
            CharacterWorkspaceId id,
            WorkspaceDocument document)
        {
            CreateCallCount++;
            LastCreateOwner = owner;
            return _inner.CreateWorkspaceDocument(owner, id, document);
        }

        public IReadOnlyList<WorkspaceStoreEntry> List()
        {
            return _inner.List();
        }

        public IReadOnlyList<WorkspaceStoreEntry> List(OwnerScope owner)
        {
            return _inner.List(owner);
        }

        public WorkspaceStoreReadResult Get(CharacterWorkspaceId id)
        {
            GetCallCount++;
            return _inner.Get(id);
        }

        public WorkspaceStoreReadResult Get(OwnerScope owner, CharacterWorkspaceId id)
        {
            GetCallCount++;
            return _inner.Get(owner, id);
        }

        public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(CharacterWorkspaceId id, long expectedContentRevision, WorkspaceDocument document)
            => _inner.ReplaceWorkspaceDocument(id, expectedContentRevision, document);

        public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(OwnerScope owner, CharacterWorkspaceId id, long expectedContentRevision, WorkspaceDocument document)
            => _inner.ReplaceWorkspaceDocument(owner, id, expectedContentRevision, document);

        public WorkspaceStoreMutationResult SaveCheckpoint(CharacterWorkspaceId id, long expectedContentRevision)
            => _inner.SaveCheckpoint(id, expectedContentRevision);

        public WorkspaceStoreMutationResult SaveCheckpoint(OwnerScope owner, CharacterWorkspaceId id, long expectedContentRevision)
            => _inner.SaveCheckpoint(owner, id, expectedContentRevision);

        public WorkspaceStoreMutationResult Delete(CharacterWorkspaceId id, long expectedContentRevision)
            => _inner.Delete(id, expectedContentRevision);

        public WorkspaceStoreMutationResult Delete(OwnerScope owner, CharacterWorkspaceId id, long expectedContentRevision)
            => _inner.Delete(owner, id, expectedContentRevision);
    }

    private sealed class ThrowingCharacterFileQueries : ICharacterFileQueries
    {
        public CharacterFileSummary ParseSummary(CharacterDocument document)
        {
            throw new FormatException("Malformed summary payload.");
        }

        public CharacterValidationResult Validate(CharacterDocument document)
        {
            return new CharacterValidationResult(false, []);
        }
    }

    private sealed class NoopCharacterSectionQueries : ICharacterSectionQueries
    {
        public object ParseSection(string sectionId, CharacterDocument document)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class NoopCharacterMetadataCommands : ICharacterMetadataCommands
    {
        public UpdateCharacterMetadataResult UpdateMetadata(UpdateCharacterMetadataCommand command)
        {
            throw new NotSupportedException();
        }
    }

    private static WorkspaceService CreateWorkspaceService(
        IWorkspaceStore workspaceStore,
        ICharacterFileQueries fileQueries,
        ICharacterSectionQueries sectionQueries,
        ICharacterMetadataCommands metadataCommands,
        params IRulesetWorkspaceCodec[] additionalCodecs)
    {
        IRulesetWorkspaceCodec[] codecs =
        [
            new Sr5WorkspaceCodec(
                fileQueries,
                sectionQueries,
                metadataCommands),
            new Sr6WorkspaceCodec(
                fileQueries,
                sectionQueries,
                metadataCommands),
            .. additionalCodecs
        ];
        IRulesetWorkspaceCodecResolver resolver = new RulesetWorkspaceCodecResolver(
            codecs);
        return new WorkspaceService(workspaceStore, resolver, new WorkspaceImportRulesetDetector());
    }

    private static Sr6WorkspaceCodec CreateSr6WorkspaceCodec()
        => new(
            new XmlCharacterFileQueries(new CharacterFileService()),
            new XmlCharacterSectionQueries(new CharacterSectionService()),
            new XmlCharacterMetadataCommands(new CharacterFileService()));

    private sealed class RecordingWorkspaceCodec : IRulesetWorkspaceCodec
    {
        private readonly bool _includeContacts;

        public RecordingWorkspaceCodec(bool includeContacts = true)
        {
            _includeContacts = includeContacts;
        }

        public string RulesetId => "sr6";

        public int SchemaVersion => 7;

        public string PayloadKind => "sr6/custom-payload";

        public WorkspacePayloadEnvelope? LastSummaryEnvelope { get; private set; }

        public WorkspacePayloadEnvelope? LastDownloadEnvelope { get; private set; }

        public WorkspacePayloadEnvelope? LastExportEnvelope { get; private set; }

        public WorkspacePayloadEnvelope? LastValidationEnvelope { get; private set; }

        public WorkspacePayloadEnvelope WrapImport(string rulesetId, WorkspaceImportDocument document)
        {
            return new WorkspacePayloadEnvelope(
                RulesetId: RulesetDefaults.NormalizeOptional(rulesetId) ?? string.Empty,
                SchemaVersion: SchemaVersion,
                PayloadKind: PayloadKind,
                Payload: document.Content);
        }

        public CharacterFileSummary ParseSummary(WorkspacePayloadEnvelope envelope)
        {
            LastSummaryEnvelope = envelope;
            return new CharacterFileSummary(
                Name: "Codec Runner",
                Alias: "SR6",
                Metatype: string.Empty,
                BuildMethod: string.Empty,
                CreatedVersion: string.Empty,
                AppVersion: string.Empty,
                Karma: 0m,
                Nuyen: 0m,
                Created: false);
        }

        public object ParseSection(string sectionId, WorkspacePayloadEnvelope envelope)
        {
            return sectionId switch
            {
                "build-lab" => new BuildLabConceptIntakeProjection(
                    WorkspaceId: "pending-workspace",
                    WorkflowId: "workflow.build-lab",
                    Title: "Codec Runner Build Lab Intake",
                    Summary: "Codec-provided Build Lab payload.",
                    RulesetId: "sr6",
                    BuildMethod: "Priority",
                    IntakeFields:
                    [
                        new BuildLabIntakeField("concept", "Concept", BuildLabFieldKinds.Text, "Codec Runner")
                    ],
                    RoleBadges:
                    [
                        new BuildLabBadge("street-samurai", "Street Samurai", BuildLabBadgeKinds.Role, true)
                    ],
                    ConstraintBadges: [],
                    ProvenanceBadges: [],
                    Variants: [],
                    ProgressionTimelines: [],
                    Actions: []),
                "profile" => new CharacterProfileSection(
                    Name: "Codec Runner",
                    Alias: "SR6",
                    PlayerName: string.Empty,
                    Metatype: "Human",
                    Metavariant: string.Empty,
                    Sex: string.Empty,
                    Age: string.Empty,
                    Height: string.Empty,
                    Weight: string.Empty,
                    Hair: string.Empty,
                    Eyes: string.Empty,
                    Skin: string.Empty,
                    Concept: string.Empty,
                    Description: string.Empty,
                    Background: string.Empty,
                    CreatedVersion: string.Empty,
                    AppVersion: string.Empty,
                    BuildMethod: "Priority",
                    GameplayOption: string.Empty,
                    Created: true,
                    Adept: false,
                    Magician: false,
                    Technomancer: false,
                    AI: false,
                    MainMugshotIndex: 0,
                    MugshotCount: 0),
                "progress" => new CharacterProgressSection(0m, 0m, 0m, 0, 0, 0, 0, 0, 0, 0, 0, 0, 6m, 0, 0, false, false, false),
                "attributes" => new CharacterAttributesSection(1, [new CharacterAttributeSummary("Reaction", 5, 7)]),
                "skills" => new CharacterSkillsSection(1, 0, [new CharacterSkillSummary("skill-1", string.Empty, "Combat", false, 6, 0, ["Pistols"])]),
                "inventory" => new CharacterInventorySection(1, 0, 0, 0, 0, ["Medkit"], [], [], [], []),
                "qualities" => new CharacterQualitiesSection(1, [new CharacterQualitySummary("First Impression", "Core", 11)]),
                "contacts" => new CharacterContactsSection(1, [new CharacterContactSummary("Fixer", "Broker", "Seattle", 4, 3)]),
                _ => throw new NotSupportedException()
            };
        }

        public CharacterValidationResult Validate(WorkspacePayloadEnvelope envelope)
        {
            LastValidationEnvelope = envelope;
            bool valid = envelope.RulesetId == RulesetId
                && envelope.SchemaVersion == SchemaVersion
                && envelope.PayloadKind == PayloadKind
                && envelope.Payload == "<codec-export/>";
            return new CharacterValidationResult(valid, []);
        }

        public WorkspacePayloadEnvelope UpdateMetadata(WorkspacePayloadEnvelope envelope, UpdateWorkspaceMetadata command)
        {
            throw new NotSupportedException();
        }

        public WorkspaceDownloadReceipt BuildDownload(CharacterWorkspaceId id, WorkspacePayloadEnvelope envelope, WorkspaceDocumentFormat format)
        {
            LastDownloadEnvelope = envelope;
            return new WorkspaceDownloadReceipt(
                Id: id,
                Format: format,
                ContentBase64: Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("codec-download")),
                FileName: "codec-export.sr6pkg",
                DocumentLength: 16,
                RulesetId: envelope.RulesetId);
        }

        public DataExportBundle BuildExportBundle(WorkspacePayloadEnvelope envelope)
        {
            LastExportEnvelope = envelope;
            return new DataExportBundle(
                Summary: ParseSummary(envelope),
                Profile: (CharacterProfileSection)ParseSection("profile", envelope),
                Progress: (CharacterProgressSection)ParseSection("progress", envelope),
                Attributes: (CharacterAttributesSection)ParseSection("attributes", envelope),
                Skills: (CharacterSkillsSection)ParseSection("skills", envelope),
                Inventory: (CharacterInventorySection)ParseSection("inventory", envelope),
                Qualities: (CharacterQualitiesSection)ParseSection("qualities", envelope),
                Contacts: _includeContacts ? (CharacterContactsSection)ParseSection("contacts", envelope) : null);
        }
    }

    private sealed class ProfilelessUpdateWorkspaceCodec : IRulesetWorkspaceCodec
    {
        public string RulesetId => "sr6";

        public int SchemaVersion => 1;

        public string PayloadKind => "sr6/custom-payload";

        public WorkspacePayloadEnvelope WrapImport(string rulesetId, WorkspaceImportDocument document)
            => new(RulesetDefaults.NormalizeOptional(rulesetId) ?? string.Empty, SchemaVersion, PayloadKind, document.Content);

        public CharacterFileSummary ParseSummary(WorkspacePayloadEnvelope envelope)
            => new("Codec Runner", "Alias", "Human", "Priority", "1.0", "1.0", 0m, 0m, true);

        public object ParseSection(string sectionId, WorkspacePayloadEnvelope envelope)
            => sectionId switch
            {
                "profile" => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["status"] = "missing-profile"
                },
                _ => new object()
            };

        public CharacterValidationResult Validate(WorkspacePayloadEnvelope envelope)
            => new(true, []);

        public WorkspacePayloadEnvelope UpdateMetadata(WorkspacePayloadEnvelope envelope, UpdateWorkspaceMetadata command)
            => envelope with { Payload = "<updated/>" };

        public WorkspaceDownloadReceipt BuildDownload(CharacterWorkspaceId id, WorkspacePayloadEnvelope envelope, WorkspaceDocumentFormat format)
            => throw new NotSupportedException();

        public DataExportBundle BuildExportBundle(WorkspacePayloadEnvelope envelope)
            => throw new NotSupportedException();
    }

    private sealed class FlakySummaryWorkspaceCodec : IRulesetWorkspaceCodec
    {
        public string RulesetId => "sr6";

        public int SchemaVersion => 1;

        public string PayloadKind => "sr6/custom-payload";

        public WorkspacePayloadEnvelope WrapImport(string rulesetId, WorkspaceImportDocument document)
            => new(RulesetDefaults.NormalizeOptional(rulesetId) ?? string.Empty, SchemaVersion, PayloadKind, document.Content);

        public CharacterFileSummary ParseSummary(WorkspacePayloadEnvelope envelope)
        {
            if (string.Equals(envelope.Payload, "<bad/>", StringComparison.Ordinal))
            {
                throw new FormatException("bad summary");
            }

            return new CharacterFileSummary("Codec Runner", "SR6", "Human", "Priority", "1.0", "1.0", 0m, 0m, false);
        }

        public object ParseSection(string sectionId, WorkspacePayloadEnvelope envelope) => throw new NotSupportedException();

        public CharacterValidationResult Validate(WorkspacePayloadEnvelope envelope) => new(true, []);

        public WorkspacePayloadEnvelope UpdateMetadata(WorkspacePayloadEnvelope envelope, UpdateWorkspaceMetadata command) => envelope;

        public WorkspaceDownloadReceipt BuildDownload(CharacterWorkspaceId id, WorkspacePayloadEnvelope envelope, WorkspaceDocumentFormat format) => throw new NotSupportedException();

        public DataExportBundle BuildExportBundle(WorkspacePayloadEnvelope envelope) => throw new NotSupportedException();
    }

    private sealed class ListWorkspaceStore : IWorkspaceStore
    {
        private readonly Dictionary<string, WorkspaceStoredDocument> _documents = new(StringComparer.Ordinal);
        private readonly List<WorkspaceStoreEntry> _entries = [];

        public void Seed(CharacterWorkspaceId id, WorkspaceDocument document)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            _documents[id.Value] = new WorkspaceStoredDocument(id, document, 1, 0, now);
            _entries.Add(new WorkspaceStoreEntry(id, now, 1, 0));
        }

        public void SeedMissing(CharacterWorkspaceId id)
        {
            _entries.Add(new WorkspaceStoreEntry(id, DateTimeOffset.UtcNow, 1, 0));
        }

        public WorkspaceStoreMutationResult CreateWorkspaceDocument(WorkspaceDocument document)
            => CreateWorkspaceDocument(OwnerScope.LocalSingleUser, document);

        public WorkspaceStoreMutationResult CreateWorkspaceDocument(OwnerScope owner, WorkspaceDocument document)
        {
            CharacterWorkspaceId id = new(Guid.NewGuid().ToString("N"));
            Seed(id, document);
            return new WorkspaceStoreMutationResult(WorkspaceOperationOutcome.Success, _entries[^1]);
        }

        public WorkspaceStoreMutationResult CreateWorkspaceDocument(
            CharacterWorkspaceId id,
            WorkspaceDocument document)
            => CreateWorkspaceDocument(OwnerScope.LocalSingleUser, id, document);

        public WorkspaceStoreMutationResult CreateWorkspaceDocument(
            OwnerScope owner,
            CharacterWorkspaceId id,
            WorkspaceDocument document)
        {
            if (_documents.ContainsKey(id.Value))
            {
                return new WorkspaceStoreMutationResult(WorkspaceOperationOutcome.Conflict);
            }

            Seed(id, document);
            return new WorkspaceStoreMutationResult(WorkspaceOperationOutcome.Success, _entries[^1]);
        }

        public IReadOnlyList<WorkspaceStoreEntry> List() => List(OwnerScope.LocalSingleUser);

        public IReadOnlyList<WorkspaceStoreEntry> List(OwnerScope owner) => _entries;

        public WorkspaceStoreReadResult Get(CharacterWorkspaceId id) => Get(OwnerScope.LocalSingleUser, id);

        public WorkspaceStoreReadResult Get(OwnerScope owner, CharacterWorkspaceId id)
            => _documents.TryGetValue(id.Value, out WorkspaceStoredDocument? document)
                ? new WorkspaceStoreReadResult(WorkspaceOperationOutcome.Success, document)
                : new WorkspaceStoreReadResult(WorkspaceOperationOutcome.Missing);

        public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(CharacterWorkspaceId id, long expectedContentRevision, WorkspaceDocument document)
            => UnsupportedMutation();

        public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(OwnerScope owner, CharacterWorkspaceId id, long expectedContentRevision, WorkspaceDocument document)
            => UnsupportedMutation();

        public WorkspaceStoreMutationResult SaveCheckpoint(CharacterWorkspaceId id, long expectedContentRevision)
            => UnsupportedMutation();

        public WorkspaceStoreMutationResult SaveCheckpoint(OwnerScope owner, CharacterWorkspaceId id, long expectedContentRevision)
            => UnsupportedMutation();

        public WorkspaceStoreMutationResult Delete(CharacterWorkspaceId id, long expectedContentRevision)
            => UnsupportedMutation();

        public WorkspaceStoreMutationResult Delete(OwnerScope owner, CharacterWorkspaceId id, long expectedContentRevision)
            => UnsupportedMutation();

        private static WorkspaceStoreMutationResult UnsupportedMutation()
            => new(WorkspaceOperationOutcome.Unavailable, Error: "List fixture does not support mutations.");
    }
}
