#nullable enable annotations

using System;
using System.Collections.Generic;
using System.Linq;
using Chummer.Application.Content;
using Chummer.Contracts.Content;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Presentation;
using Chummer.Contracts.Rulesets;
using Chummer.Rulesets.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class ActiveRuntimeStatusServiceTests
{
    [TestMethod]
    public void Active_runtime_status_service_prefers_pinned_global_default_profile_and_projects_runtime_summary()
    {
        ActiveRuntimeStatusProjection expected = new(
            ProfileId: "campaign.sr5.shadowops",
            Title: "Seattle ShadowOps",
            RulesetId: RulesetDefaults.Sr5,
            RuntimeFingerprint: "sha256:shadowops",
            InstallState: ArtifactInstallStates.Pinned,
            InstalledTargetKind: RuleProfileApplyTargetKinds.GlobalDefaults,
            InstalledTargetId: "global",
            RulePackCount: 1,
            ProviderBindingCount: 1,
            WarningCount: 2);
        DefaultActiveRuntimeStatusService service = new(
            new RuleProfileRegistryServiceStub(
            [
                CreateEntry(
                    profileId: "official.sr5.core",
                    title: "Official SR5 Core",
                    rulesetId: RulesetDefaults.Sr5,
                    install: new ArtifactInstallState(ArtifactInstallStates.Available),
                    runtimeFingerprint: "sha256:official"),
                CreateEntry(
                    profileId: expected.ProfileId,
                    title: expected.Title,
                    rulesetId: expected.RulesetId,
                    install: new ArtifactInstallState(
                        State: expected.InstallState,
                        InstalledAtUtc: DateTimeOffset.Parse("2026-03-06T12:00:00+00:00"),
                        InstalledTargetKind: expected.InstalledTargetKind,
                        InstalledTargetId: expected.InstalledTargetId,
                        RuntimeFingerprint: expected.RuntimeFingerprint),
                    runtimeFingerprint: expected.RuntimeFingerprint,
                    rulePackCount: expected.RulePackCount,
                    providerBindingCount: expected.ProviderBindingCount)
            ]),
            new RuntimeInspectorServiceStub(
                ("campaign.sr5.shadowops", RulesetDefaults.Sr5),
                CreateRuntimeProjection("campaign.sr5.shadowops", RulesetDefaults.Sr5, warningCount: 2)));

        ActiveRuntimeStatusProjection? projection = service.GetActiveProfileStatus(OwnerScope.LocalSingleUser, RulesetDefaults.Sr5);

        Assert.IsNotNull(projection);
        Assert.AreEqual(expected.ProfileId, projection.ProfileId);
        Assert.AreEqual(expected.Title, projection.Title);
        Assert.AreEqual(expected.RulesetId, projection.RulesetId);
        Assert.AreEqual(expected.RuntimeFingerprint, projection.RuntimeFingerprint);
        Assert.AreEqual(expected.InstallState, projection.InstallState);
        Assert.AreEqual(expected.InstalledTargetKind, projection.InstalledTargetKind);
        Assert.AreEqual(expected.InstalledTargetId, projection.InstalledTargetId);
        Assert.AreEqual(expected.RulePackCount, projection.RulePackCount);
        Assert.AreEqual(expected.ProviderBindingCount, projection.ProviderBindingCount);
        Assert.AreEqual(expected.WarningCount, projection.WarningCount);
    }

    [TestMethod]
    public void Active_runtime_status_service_falls_back_to_requested_official_core_when_no_profile_is_installed()
    {
        DefaultActiveRuntimeStatusService service = new(
            new RuleProfileRegistryServiceStub(
            [
                CreateEntry(
                    profileId: "official.sr5.core",
                    title: "Official SR5 Core",
                    rulesetId: RulesetDefaults.Sr5,
                    install: new ArtifactInstallState(ArtifactInstallStates.Available),
                    runtimeFingerprint: "sha256:official-sr5"),
                CreateEntry(
                    profileId: "official.sr6.core",
                    title: "Official SR6 Core",
                    rulesetId: RulesetDefaults.Sr6,
                    install: new ArtifactInstallState(ArtifactInstallStates.Available),
                    runtimeFingerprint: "sha256:official-sr6")
            ]),
            new RuntimeInspectorServiceStub(
                ("official.sr6.core", RulesetDefaults.Sr6),
                CreateRuntimeProjection("official.sr6.core", RulesetDefaults.Sr6, warningCount: 1)));

        ActiveRuntimeStatusProjection? projection = service.GetActiveProfileStatus(OwnerScope.LocalSingleUser, RulesetDefaults.Sr6);

        Assert.IsNotNull(projection);
        Assert.AreEqual("official.sr6.core", projection.ProfileId);
        Assert.AreEqual("Official SR6 Core", projection.Title);
        Assert.AreEqual(RulesetDefaults.Sr6, projection.RulesetId);
        Assert.AreEqual("sha256:official-sr6", projection.RuntimeFingerprint);
        Assert.AreEqual(1, projection.WarningCount);
    }

    [TestMethod]
    public void Active_runtime_status_service_builds_default_profiles_once_with_the_shared_builtin_inspector()
    {
        DefaultServices optimized = new();
        ActiveRuntimeStatusProjection? projection = optimized.Status.GetActiveProfileStatus(OwnerScope.LocalSingleUser, " SR5 ");

        Assert.IsNotNull(projection);
        Assert.AreEqual("official.sr5.core", projection.ProfileId);
        Assert.AreEqual(1, projection.WarningCount);
        Assert.AreEqual(1, optimized.Fingerprints.CallCount);
        Assert.AreEqual(1, optimized.Profiles.ListOwners.Count);
        Assert.AreEqual(1, optimized.Profiles.PublicationListCount);
        Assert.AreEqual(1, optimized.Profiles.InstallListCount);
        Assert.AreEqual(2, optimized.RulePacks.ListOwners.Count);

        DefaultServices fallback = new();
        DelegatingRuntimeInspector customInspector = new(fallback.Inspector);
        DefaultActiveRuntimeStatusService fallbackStatus = new(fallback.Registry, customInspector);
        ActiveRuntimeStatusProjection? expected = fallbackStatus.GetActiveProfileStatus(OwnerScope.LocalSingleUser, RulesetDefaults.Sr5);

        Assert.IsNotNull(expected);
        Assert.AreEqual(expected.RuntimeFingerprint, projection.RuntimeFingerprint);
        Assert.AreEqual(expected.WarningCount, projection.WarningCount);
        Assert.AreEqual(1, customInspector.CallCount);
        Assert.AreEqual(2, fallback.Fingerprints.CallCount);
        Assert.AreEqual(2, fallback.Profiles.ListOwners.Count);
        Assert.AreEqual(3, fallback.RulePacks.ListOwners.Count);
    }

    [TestMethod]
    public void Active_runtime_status_service_keeps_default_profile_reuse_scoped_to_the_current_owner()
    {
        DefaultServices services = new();
        OwnerScope alice = new("alice");
        OwnerScope bob = new("bob");
        RuleProfileRegistryEntry aliceProfile = CreateEntry("official.sr5.core", "Alice", RulesetDefaults.Sr5,
            new ArtifactInstallState(ArtifactInstallStates.Available), "sha256:alice", rulePackCount: 1);
        RuleProfileRegistryEntry bobProfile = CreateEntry("official.sr5.core", "Bob", RulesetDefaults.Sr5,
            new ArtifactInstallState(ArtifactInstallStates.Available), "sha256:bob");
        services.Profiles.SetEntries(alice, aliceProfile with
        {
            Publication = aliceProfile.Publication with { OwnerId = alice.NormalizedValue }
        });
        services.Profiles.SetEntries(bob, bobProfile with
        {
            Publication = bobProfile.Publication with { OwnerId = bob.NormalizedValue, Visibility = ArtifactVisibilityModes.Public }
        });

        ActiveRuntimeStatusProjection? aliceStatus = services.Status.GetActiveProfileStatus(alice, RulesetDefaults.Sr5);
        ActiveRuntimeStatusProjection? bobStatus = services.Status.GetActiveProfileStatus(bob, RulesetDefaults.Sr5);
        ActiveRuntimeStatusProjection? aliceAgain = services.Status.GetActiveProfileStatus(alice, RulesetDefaults.Sr5);

        Assert.IsNotNull(aliceStatus);
        Assert.IsNotNull(bobStatus);
        Assert.IsNotNull(aliceAgain);
        Assert.AreEqual("sha256:alice", aliceStatus.RuntimeFingerprint);
        Assert.AreEqual(2, aliceStatus.WarningCount);
        Assert.AreEqual("sha256:bob", bobStatus.RuntimeFingerprint);
        Assert.AreEqual(1, bobStatus.WarningCount);
        Assert.AreEqual(aliceStatus.RuntimeFingerprint, aliceAgain.RuntimeFingerprint);
        Assert.AreEqual(aliceStatus.WarningCount, aliceAgain.WarningCount);
        Assert.AreEqual(alice, services.Profiles.ListOwners[0]);
        Assert.AreEqual(bob, services.Profiles.ListOwners[1]);
        Assert.AreEqual(alice, services.Profiles.ListOwners[2]);
        Assert.AreEqual("alice,bob,alice", string.Join(",", services.Profiles.ListOwners.Select(owner => owner.NormalizedValue)));
        Assert.AreEqual("alice,alice,bob,bob,alice,alice", string.Join(",", services.RulePacks.ListOwners.Select(owner => owner.NormalizedValue)));
        Assert.AreEqual(3, services.Fingerprints.CallCount);
    }

    [TestMethod]
    public void Active_runtime_status_service_reads_changed_default_profile_data_on_every_call()
    {
        DefaultServices services = new();
        OwnerScope owner = OwnerScope.LocalSingleUser;
        ActiveRuntimeStatusProjection? initial = services.Status.GetActiveProfileStatus(owner, RulesetDefaults.Sr5);
        services.Profiles.SetEntries(owner, CreateEntry("official.sr5.core", "Changed profile", RulesetDefaults.Sr5,
            new ArtifactInstallState(
                State: ArtifactInstallStates.Pinned,
                InstalledTargetKind: RuleProfileApplyTargetKinds.GlobalDefaults,
                RuntimeFingerprint: "sha256:old"),
            "sha256:changed", rulePackCount: 1));

        ActiveRuntimeStatusProjection? changed = services.Status.GetActiveProfileStatus(owner, RulesetDefaults.Sr5);
        services.Profiles.SetEntries(owner);
        ActiveRuntimeStatusProjection? restored = services.Status.GetActiveProfileStatus(owner, RulesetDefaults.Sr5);

        Assert.IsNotNull(initial);
        Assert.IsNotNull(changed);
        Assert.IsNotNull(restored);
        Assert.AreEqual(1, initial.WarningCount);
        Assert.AreEqual("Changed profile", changed.Title);
        Assert.AreEqual("sha256:changed", changed.RuntimeFingerprint);
        Assert.AreEqual(ArtifactInstallStates.Pinned, changed.InstallState);
        Assert.AreEqual(3, changed.WarningCount);
        Assert.AreEqual(initial.RuntimeFingerprint, restored.RuntimeFingerprint);
        Assert.AreEqual(initial.WarningCount, restored.WarningCount);
        Assert.AreEqual(3, services.Profiles.ListOwners.Count);
        Assert.AreEqual(3, services.Fingerprints.CallCount);

        RuntimeInspectorProjection? direct = services.Inspector.GetProfileProjection(owner, initial.ProfileId, RulesetDefaults.Sr5);
        Assert.IsNotNull(direct);
        Assert.AreEqual(restored.WarningCount, direct.Warnings.Count);
        Assert.AreEqual(4, services.Profiles.ListOwners.Count);
        Assert.AreEqual(4, services.Fingerprints.CallCount);
    }

    [TestMethod]
    public void Active_runtime_status_service_does_not_reuse_profiles_from_a_different_builtin_registry()
    {
        DefaultServices listed = new();
        DefaultServices inspected = new();
        OwnerScope owner = OwnerScope.LocalSingleUser;
        inspected.Profiles.SetEntries(owner, CreateEntry("official.sr5.core", "Inspector profile", RulesetDefaults.Sr5,
            new ArtifactInstallState(ArtifactInstallStates.Available), "sha256:inspected"));
        DefaultActiveRuntimeStatusService status = new(listed.Registry, inspected.Inspector);

        ActiveRuntimeStatusProjection? projection = status.GetActiveProfileStatus(owner, RulesetDefaults.Sr5);

        Assert.IsNotNull(projection);
        Assert.AreEqual("Shadowrun Fifth Edition Core", projection.Title);
        Assert.AreEqual(2, projection.WarningCount);
        Assert.AreEqual(1, listed.Profiles.ListOwners.Count);
        Assert.AreEqual(1, inspected.Profiles.ListOwners.Count);
        Assert.AreEqual(1, listed.Fingerprints.CallCount);
        Assert.AreEqual(1, inspected.Fingerprints.CallCount);
    }

    [TestMethod]
    public void Active_runtime_status_service_preserves_custom_registry_lookup_and_denial()
    {
        DefaultServices services = new();
        OwnerScope owner = new("custom-owner");
        RuleProfileRegistryEntry listed = CreateEntry("official.sr5.core", "Listed", RulesetDefaults.Sr5,
            new ArtifactInstallState(ArtifactInstallStates.Available), "sha256:listed");
        RuleProfileRegistryServiceStub registry = new([listed]);
        registry.GetOverride = (requestedOwner, profileId, rulesetId) =>
        {
            Assert.AreEqual(owner, requestedOwner);
            Assert.AreEqual(listed.Manifest.ProfileId, profileId);
            Assert.AreEqual(RulesetDefaults.Sr5, rulesetId);
            return listed with { Publication = listed.Publication with { Visibility = ArtifactVisibilityModes.Public } };
        };
        DefaultRuntimeInspectorService inspector = new(services.Plugins, registry, services.RulePacks);
        DefaultActiveRuntimeStatusService status = new(registry, inspector);

        ActiveRuntimeStatusProjection? allowed = status.GetActiveProfileStatus(owner, RulesetDefaults.Sr5);
        registry.GetOverride = (_, _, _) => null;
        ActiveRuntimeStatusProjection? denied = status.GetActiveProfileStatus(owner, RulesetDefaults.Sr5);

        Assert.IsNotNull(allowed);
        Assert.IsNotNull(denied);
        Assert.AreEqual(1, allowed.WarningCount);
        Assert.AreEqual(0, denied.WarningCount);
        Assert.AreEqual(2, registry.GetCount);
    }

    [TestMethod]
    public void Active_runtime_status_service_preserves_custom_inspector_results_with_a_builtin_registry()
    {
        DefaultServices services = new();
        OwnerScope owner = new("custom-inspector-owner");
        RuntimeInspectorServiceStub inspector = new(("official.sr5.core", RulesetDefaults.Sr5),
            CreateRuntimeProjection("official.sr5.core", RulesetDefaults.Sr5, warningCount: 7));
        DefaultActiveRuntimeStatusService status = new(services.Registry, inspector);

        ActiveRuntimeStatusProjection? projection = status.GetActiveProfileStatus(owner, RulesetDefaults.Sr5);

        Assert.IsNotNull(projection);
        Assert.AreEqual(7, projection.WarningCount);
        Assert.AreEqual(1, inspector.CallCount);
        Assert.AreEqual(owner, inspector.LastOwner);
        Assert.AreEqual(1, services.Fingerprints.CallCount);
    }

    [TestMethod]
    public void Active_runtime_status_service_keeps_the_narrowed_lookup_when_no_ruleset_is_requested()
    {
        DefaultServices services = new();

        ActiveRuntimeStatusProjection? projection = services.Status.GetActiveProfileStatus(OwnerScope.LocalSingleUser);

        Assert.IsNotNull(projection);
        Assert.AreEqual(RulesetDefaults.Sr5, projection.RulesetId);
        Assert.AreEqual(1, projection.WarningCount);
        Assert.AreEqual(3, services.Fingerprints.CallCount);
        Assert.AreEqual(3, services.Profiles.ListOwners.Count);
    }

    [TestMethod]
    public void Active_runtime_status_service_keeps_the_lookup_when_profile_ids_are_ambiguous()
    {
        DefaultServices services = new();
        services.Profiles.FilterRulesets = false;
        services.Profiles.SetEntries(OwnerScope.LocalSingleUser,
            CreateEntry("official.sr5.core", "Selected", RulesetDefaults.Sr5,
                new ArtifactInstallState(State: ArtifactInstallStates.Pinned, InstalledTargetKind: RuleProfileApplyTargetKinds.GlobalDefaults),
                "sha256:selected"),
            CreateEntry("official.sr5.core", "Other ruleset", RulesetDefaults.Sr6,
                new ArtifactInstallState(ArtifactInstallStates.Available), "sha256:other"));

        ActiveRuntimeStatusProjection? projection = services.Status.GetActiveProfileStatus(OwnerScope.LocalSingleUser, RulesetDefaults.Sr5);

        Assert.IsNotNull(projection);
        Assert.AreEqual("Selected", projection.Title);
        Assert.AreEqual(2, projection.WarningCount);
        Assert.AreEqual(2, services.Fingerprints.CallCount);
        Assert.AreEqual(2, services.Profiles.ListOwners.Count);
    }

    [TestMethod]
    public void Active_runtime_status_service_keeps_the_lookup_when_the_selected_ruleset_differs_from_the_request()
    {
        DefaultServices services = new();
        services.Profiles.FilterRulesets = false;
        services.Profiles.SetEntries(OwnerScope.LocalSingleUser,
            CreateEntry("campaign.sr6.profile", "Other ruleset", RulesetDefaults.Sr6,
                new ArtifactInstallState(State: ArtifactInstallStates.Pinned, InstalledTargetKind: RuleProfileApplyTargetKinds.GlobalDefaults),
                "sha256:other"));

        ActiveRuntimeStatusProjection? projection = services.Status.GetActiveProfileStatus(OwnerScope.LocalSingleUser, RulesetDefaults.Sr5);

        Assert.IsNotNull(projection);
        Assert.AreEqual(RulesetDefaults.Sr6, projection.RulesetId);
        Assert.AreEqual(2, projection.WarningCount);
        Assert.AreEqual("sr5,sr6", string.Join(",", services.Profiles.ListRulesets));
        Assert.AreEqual(2, services.Fingerprints.CallCount);
    }

    private static RuleProfileRegistryEntry CreateEntry(
        string profileId,
        string title,
        string rulesetId,
        ArtifactInstallState install,
        string runtimeFingerprint,
        int rulePackCount = 0,
        int providerBindingCount = 0)
    {
        ArtifactVersionReference[] rulePacks = Enumerable.Range(1, rulePackCount)
            .Select(index => new ArtifactVersionReference($"pack-{index}", $"1.0.{index}"))
            .ToArray();
        Dictionary<string, string> providerBindings = Enumerable.Range(1, providerBindingCount)
            .ToDictionary(
                index => $"capability-{index}",
                index => $"provider-{index}",
                StringComparer.Ordinal);

        return new RuleProfileRegistryEntry(
            new RuleProfileManifest(
                ProfileId: profileId,
                Title: title,
                Description: $"{title} runtime.",
                RulesetId: rulesetId,
                Audience: RuleProfileAudienceKinds.General,
                CatalogKind: RuleProfileCatalogKinds.Official,
                RulePacks: rulePacks.Select(pack => new RuleProfilePackSelection(pack, Required: true, EnabledByDefault: true)).ToArray(),
                DefaultToggles: [],
                RuntimeLock: new ResolvedRuntimeLock(
                    RulesetId: rulesetId,
                    ContentBundles:
                    [
                        new ContentBundleDescriptor(
                            BundleId: $"official.{rulesetId}.base",
                            RulesetId: rulesetId,
                            Version: "schema-1",
                            Title: $"{title} Base",
                            Description: "Built-in bundle.",
                            AssetPaths: ["data/", "lang/"])
                    ],
                    RulePacks: rulePacks,
                    ProviderBindings: providerBindings,
                    EngineApiVersion: "rulepack-v1",
                    RuntimeFingerprint: runtimeFingerprint),
                UpdateChannel: RuleProfileUpdateChannels.Stable),
            new RuleProfilePublicationMetadata(
                OwnerId: "local-single-user",
                Visibility: ArtifactVisibilityModes.LocalOnly,
                PublicationStatus: RuleProfilePublicationStatuses.Published,
                Review: new RulePackReviewDecision(RulePackReviewStates.NotRequired),
                Shares: []),
            install);
    }

    private static RuntimeInspectorProjection CreateRuntimeProjection(string profileId, string rulesetId, int warningCount)
    {
        return new RuntimeInspectorProjection(
            TargetKind: RuntimeInspectorTargetKinds.RuntimeLock,
            TargetId: profileId,
            RuntimeLock: new ResolvedRuntimeLock(
                RulesetId: rulesetId,
                ContentBundles:
                [
                    new ContentBundleDescriptor(
                        BundleId: $"official.{rulesetId}.base",
                        RulesetId: rulesetId,
                        Version: "schema-1",
                        Title: "Base",
                        Description: "Built-in bundle.",
                        AssetPaths: ["data/", "lang/"])
                ],
                RulePacks: [],
                ProviderBindings: new Dictionary<string, string>(StringComparer.Ordinal),
                EngineApiVersion: "rulepack-v1",
                RuntimeFingerprint: $"sha256:{profileId}"),
            Install: new ArtifactInstallState(ArtifactInstallStates.Available),
            ResolvedRulePacks: [],
            ProviderBindings: [],
            CompatibilityDiagnostics:
            [
                new RuntimeLockCompatibilityDiagnostic(
                    State: RuntimeLockCompatibilityStates.Compatible,
                    Message: "Compatible.",
                    RequiredRulesetId: rulesetId,
                    RequiredRuntimeFingerprint: $"sha256:{profileId}")
            ],
            Warnings: Enumerable.Range(1, warningCount)
                .Select(index => new RuntimeInspectorWarning(
                    Kind: RuntimeInspectorWarningKinds.Compatibility,
                    Severity: RuntimeInspectorWarningSeverityLevels.Warning,
                    Message: $"Warning {index}",
                    SubjectId: profileId))
                .ToArray(),
            MigrationPreview: [],
            GeneratedAtUtc: DateTimeOffset.UtcNow);
    }

    private sealed class DefaultServices
    {
        public DefaultServices()
        {
            Registry = new DefaultRuleProfileRegistryService(Plugins, RulePacks, Profiles, Profiles, Profiles, Fingerprints);
            Inspector = new DefaultRuntimeInspectorService(Plugins, Registry, RulePacks);
            Status = new DefaultActiveRuntimeStatusService(Registry, Inspector);
        }

        public RulesetPluginRegistry Plugins { get; } = new(
        [
            new StatusRulesetPlugin(RulesetDefaults.Sr5, "Shadowrun Fifth Edition", 5),
            new StatusRulesetPlugin(RulesetDefaults.Sr6, "Shadowrun Sixth Edition", 6)
        ]);

        public OwnerProfileStore Profiles { get; } = new();

        public EmptyRulePackRegistry RulePacks { get; } = new();

        public CountingFingerprintService Fingerprints { get; } = new();

        public DefaultRuleProfileRegistryService Registry { get; }

        public DefaultRuntimeInspectorService Inspector { get; }

        public DefaultActiveRuntimeStatusService Status { get; }
    }

    private sealed class OwnerProfileStore : IRuleProfileManifestStore, IRuleProfilePublicationStore, IRuleProfileInstallStateStore
    {
        private readonly Dictionary<string, RuleProfileRegistryEntry[]> _entries = new(StringComparer.Ordinal);

        public List<OwnerScope> ListOwners { get; } = [];

        public List<string?> ListRulesets { get; } = [];

        public int PublicationListCount { get; private set; }

        public int InstallListCount { get; private set; }

        public bool FilterRulesets { get; set; } = true;

        public void SetEntries(OwnerScope owner, params RuleProfileRegistryEntry[] entries) => _entries[owner.NormalizedValue] = entries;

        private IEnumerable<RuleProfileRegistryEntry> Select(OwnerScope owner, string? rulesetId)
        {
            RuleProfileRegistryEntry[] entries = _entries.GetValueOrDefault(owner.NormalizedValue) ?? [];
            string? normalizedRulesetId = RulesetDefaults.NormalizeOptional(rulesetId);
            return FilterRulesets && normalizedRulesetId is not null
                ? entries.Where(entry => string.Equals(entry.Manifest.RulesetId, normalizedRulesetId, StringComparison.Ordinal))
                : entries;
        }

        IReadOnlyList<RuleProfileManifestRecord> IRuleProfileManifestStore.List(OwnerScope owner, string? rulesetId)
        {
            ListOwners.Add(owner);
            ListRulesets.Add(rulesetId);
            return Select(owner, rulesetId).Select(entry => new RuleProfileManifestRecord(entry.Manifest)).ToArray();
        }

        IReadOnlyList<RuleProfilePublicationRecord> IRuleProfilePublicationStore.List(OwnerScope owner, string? rulesetId)
        {
            PublicationListCount++;
            return Select(owner, rulesetId)
                .Select(entry => new RuleProfilePublicationRecord(entry.Manifest.ProfileId, entry.Manifest.RulesetId, entry.Publication))
                .ToArray();
        }

        IReadOnlyList<RuleProfileInstallRecord> IRuleProfileInstallStateStore.List(OwnerScope owner, string? rulesetId)
        {
            InstallListCount++;
            return Select(owner, rulesetId)
                .Select(entry => new RuleProfileInstallRecord(entry.Manifest.ProfileId, entry.Manifest.RulesetId, entry.Install))
                .ToArray();
        }

        RuleProfileManifestRecord? IRuleProfileManifestStore.Get(OwnerScope owner, string profileId, string rulesetId) => throw new NotSupportedException();

        RuleProfileManifestRecord IRuleProfileManifestStore.Upsert(OwnerScope owner, RuleProfileManifestRecord record) => throw new NotSupportedException();

        RuleProfilePublicationRecord? IRuleProfilePublicationStore.Get(OwnerScope owner, string profileId, string rulesetId) => throw new NotSupportedException();

        RuleProfilePublicationRecord IRuleProfilePublicationStore.Upsert(OwnerScope owner, RuleProfilePublicationRecord record) => throw new NotSupportedException();

        RuleProfileInstallRecord? IRuleProfileInstallStateStore.Get(OwnerScope owner, string profileId, string rulesetId) => throw new NotSupportedException();

        RuleProfileInstallRecord IRuleProfileInstallStateStore.Upsert(OwnerScope owner, RuleProfileInstallRecord record) => throw new NotSupportedException();
    }

    private sealed class EmptyRulePackRegistry : IRulePackRegistryService
    {
        public List<OwnerScope> ListOwners { get; } = [];

        public IReadOnlyList<RulePackRegistryEntry> List(OwnerScope owner, string? rulesetId = null)
        {
            ListOwners.Add(owner);
            return [];
        }

        public RulePackRegistryEntry? Get(OwnerScope owner, string packId, string? rulesetId = null) => throw new NotSupportedException();
    }

    private sealed class CountingFingerprintService : IRuntimeFingerprintService
    {
        private readonly DefaultRuntimeFingerprintService _inner = new();

        public int CallCount { get; private set; }

        public string ComputeResolvedRuntimeFingerprint(
            string rulesetId,
            IReadOnlyList<ContentBundleDescriptor> contentBundles,
            IReadOnlyList<RulePackRegistryEntry> rulePacks,
            IReadOnlyDictionary<string, string> providerBindings,
            string engineApiVersion,
            IReadOnlyDictionary<string, string>? capabilityAbiVersions = null)
        {
            CallCount++;
            return _inner.ComputeResolvedRuntimeFingerprint(rulesetId, contentBundles, rulePacks, providerBindings, engineApiVersion, capabilityAbiVersions);
        }
    }

    private sealed class DelegatingRuntimeInspector : IRuntimeInspectorService
    {
        private readonly IRuntimeInspectorService _inner;

        public DelegatingRuntimeInspector(IRuntimeInspectorService inner) => _inner = inner;

        public int CallCount { get; private set; }

        public RuntimeInspectorProjection? GetProfileProjection(OwnerScope owner, string profileId, string? rulesetId = null)
        {
            CallCount++;
            return _inner.GetProfileProjection(owner, profileId, rulesetId);
        }
    }

    private sealed class StatusRulesetPlugin : IRulesetPlugin
    {
        public StatusRulesetPlugin(string rulesetId, string displayName, int schemaVersion)
        {
            Id = new RulesetId(rulesetId);
            DisplayName = displayName;
            Serializer = new StatusSerializer(Id, schemaVersion);
        }

        public RulesetId Id { get; }

        public string DisplayName { get; }

        public IRulesetSerializer Serializer { get; }

        public IRulesetCapabilityDescriptorProvider CapabilityDescriptors { get; } = new EmptyCapabilityDescriptors();

        public IRulesetShellDefinitionProvider ShellDefinitions => throw new NotSupportedException();

        public IRulesetCatalogProvider Catalogs => throw new NotSupportedException();

        public IRulesetCapabilityHost Capabilities => throw new NotSupportedException();

        public IRulesetRuleHost Rules => throw new NotSupportedException();

        public IRulesetScriptHost Scripts => throw new NotSupportedException();
    }

    private sealed class StatusSerializer : IRulesetSerializer
    {
        public StatusSerializer(RulesetId rulesetId, int schemaVersion)
        {
            RulesetId = rulesetId;
            SchemaVersion = schemaVersion;
        }

        public RulesetId RulesetId { get; }

        public int SchemaVersion { get; }

        public WorkspacePayloadEnvelope Wrap(string payloadKind, string payload) => new(RulesetId.NormalizedValue, SchemaVersion, payloadKind, payload);
    }

    private sealed class EmptyCapabilityDescriptors : IRulesetCapabilityDescriptorProvider
    {
        public IReadOnlyList<RulesetCapabilityDescriptor> GetCapabilityDescriptors() => [];
    }

    private sealed class RuleProfileRegistryServiceStub : IRuleProfileRegistryService
    {
        private readonly IReadOnlyList<RuleProfileRegistryEntry> _entries;

        public RuleProfileRegistryServiceStub(IReadOnlyList<RuleProfileRegistryEntry> entries)
        {
            _entries = entries;
        }

        public int GetCount { get; private set; }

        public Func<OwnerScope, string, string?, RuleProfileRegistryEntry?>? GetOverride { get; set; }

        public IReadOnlyList<RuleProfileRegistryEntry> List(OwnerScope owner, string? rulesetId = null)
        {
            string? normalizedRulesetId = RulesetDefaults.NormalizeOptional(rulesetId);
            return normalizedRulesetId is null
                ? _entries
                : _entries.Where(entry => string.Equals(entry.Manifest.RulesetId, normalizedRulesetId, StringComparison.Ordinal)).ToArray();
        }

        public RuleProfileRegistryEntry? Get(OwnerScope owner, string profileId, string? rulesetId = null)
        {
            GetCount++;
            if (GetOverride is not null)
            {
                return GetOverride(owner, profileId, rulesetId);
            }

            return List(owner, rulesetId)
                .FirstOrDefault(entry => string.Equals(entry.Manifest.ProfileId, profileId, StringComparison.Ordinal));
        }
    }

    private sealed class RuntimeInspectorServiceStub : IRuntimeInspectorService
    {
        private readonly (string ProfileId, string RulesetId) _expectedKey;
        private readonly RuntimeInspectorProjection _projection;

        public RuntimeInspectorServiceStub((string ProfileId, string RulesetId) expectedKey, RuntimeInspectorProjection projection)
        {
            _expectedKey = expectedKey;
            _projection = projection;
        }

        public int CallCount { get; private set; }

        public OwnerScope LastOwner { get; private set; }

        public RuntimeInspectorProjection? GetProfileProjection(OwnerScope owner, string profileId, string? rulesetId = null)
        {
            CallCount++;
            LastOwner = owner;
            string? normalizedRulesetId = RulesetDefaults.NormalizeOptional(rulesetId);
            return string.Equals(profileId, _expectedKey.ProfileId, StringComparison.Ordinal)
                && string.Equals(normalizedRulesetId, _expectedKey.RulesetId, StringComparison.Ordinal)
                ? _projection
                : null;
        }
    }
}
