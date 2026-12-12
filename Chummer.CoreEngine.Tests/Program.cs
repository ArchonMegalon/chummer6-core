using Chummer.Application.AI;
using Chummer.Application.BuildLab;
using Chummer.Application.Campaign;
using Chummer.Application.Characters;
using Chummer.Application.Content;
using Chummer.Application.Explain;
using Chummer.Application.Hub;
using Chummer.Application.Journal;
using Chummer.Application.Seeds;
using Chummer.Application.Session;
using Chummer.Application.Simulation;
using Chummer.Application.Validation;
using Chummer.Application.Workspaces;
using Chummer.Contracts;
using Chummer.Contracts.AI;
using Chummer.Contracts.Api;
using Chummer.Contracts.BuildLab;
using Chummer.Contracts.Campaign;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using Chummer.Contracts.Diagnostics;
using Chummer.Contracts.Hub;
using Chummer.Contracts.Journal;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Presentation;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using Chummer.Contracts.Simulation;
using Chummer.Contracts.Validation;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Infrastructure.DependencyInjection;
using Chummer.Rulesets.Hosting;
using Chummer.Rulesets.Hosting.Presentation;
using Chummer.Rulesets.Sr4;
using Chummer.Rulesets.Sr5;
using Chummer.Rulesets.Sr6;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

return CoreEngineTests.Run();

internal static class CoreEngineTests
{
    public static int Run()
    {
        try
        {
            string? filter = Environment.GetEnvironmentVariable("CHUMMER_CORE_ENGINE_TEST_FILTER");
            if (string.Equals(filter, "parity-master-index", StringComparison.OrdinalIgnoreCase))
            {
                ImportParityCertificationReceiptCoversLegacyAndAdjacentOracles();
                EngineProofPackReceiptCoversRequiredOracleSuitesAndBudgets();
                MasterIndexDeterministicReceiptsStayBoundToParityTargets();
                Console.WriteLine("core-engine-tests: ok");
                return 0;
            }

            if (string.Equals(filter, "parity-m142", StringComparison.OrdinalIgnoreCase))
            {
                DenseWorkbenchAndWorkflowReceiptsStayDeterministic();
                Console.WriteLine("core-engine-tests: ok");
                return 0;
            }

            if (string.Equals(filter, "parity-m143", StringComparison.OrdinalIgnoreCase))
            {
                ExportPrintSupplementAndRuleEnvironmentReceiptsStayDeterministic();
                Console.WriteLine("core-engine-tests: ok");
                return 0;
            }

            if (string.Equals(filter, "next90-m121-action-economy", StringComparison.OrdinalIgnoreCase))
            {
                Sr6CombatRoundActionEconomyPublishesAnchoredTurnLedgerProof();
                Sr6CombatRoundActionEconomyDowngradesWhenSourceAnchorReceiptsGoMissing();
                Sr6CombatRoundActionEconomyDowngradesWhenRequiredTurnLedgerAnchorsAreMissing();
                Console.WriteLine("core-engine-tests: ok");
                return 0;
            }

            if (string.Equals(filter, "next90-m122-campaign-advance-receipts", StringComparison.OrdinalIgnoreCase))
            {
                CampaignAdvanceReceiptsStayDeterministic();
                CampaignAdvanceReceiptsDowngradeWhenAdoptionOrSpoilerStateDrifts();
                CampaignAdvanceReceiptsStayReviewRequiredWhenConflictsRemain();
                CampaignAdvanceReceiptsMarkGoalAchievedWhenRewardAndDowntimeFinishProgress();
                Console.WriteLine("core-engine-tests: ok");
                return 0;
            }

            if (string.Equals(filter, "explain-value-packets", StringComparison.OrdinalIgnoreCase))
            {
                ExplainValuePacketsStayDeterministicAndBounded();
                Console.WriteLine("core-engine-tests: ok");
                return 0;
            }

            if (string.Equals(filter, "rule-environment-studio", StringComparison.OrdinalIgnoreCase))
            {
                RuntimeLockDiffIsDeterministicAndParameterized();
                RuleEnvironmentStudioProjectionPublishesLifecycleDiffAndExplainContracts();
                RuleEnvironmentStudioProjectionPublishesFirstPinGuidance();
                RuleEnvironmentStudioProjectionPublishesClearGuidanceWhenRuntimeIsAlreadyPinned();
                RuleEnvironmentStudioProjectionPublishesExplainReceiptFloorWithoutWarnings();
                Console.WriteLine("core-engine-tests: ok");
                return 0;
            }

            if (string.Equals(filter, "core-exchange-contracts", StringComparison.OrdinalIgnoreCase))
            {
                WorkspaceExportPortabilityReceiptsCoverAllGovernedOutputLanes();
                Console.WriteLine("core-engine-tests: ok");
                return 0;
            }

            if (string.Equals(filter, "design-mirror", StringComparison.OrdinalIgnoreCase))
            {
                DesignMirrorVerificationStaysClosedWhenMirrorIsCurrent();
                DesignMirrorSyncRepairsStaleBundleAndClearsQueueRow();
                DesignMirrorVerificationAllowsSingleBoundedAuditRowForExactStaleBundle();
                DesignMirrorVerificationFailsClosedWhenAuditRowDoesNotMatchStaleBundle();
                DesignMirrorVerificationFailsClosedWhenDuplicateAuditRowsExist();
                DesignMirrorVerificationFailsClosedWhenUnexpectedProductMirrorFileRemains();
                Console.WriteLine("core-engine-tests: ok");
                return 0;
            }

            if (string.Equals(filter, "opposition-packet-contracts", StringComparison.OrdinalIgnoreCase))
            {
                OppositionPacketContractContractTests.Run();
                Console.WriteLine("core-engine-tests: ok");
                return 0;
            }

            if (string.Equals(filter, "sr5-core-providers", StringComparison.OrdinalIgnoreCase))
            {
                Sr5CoreProvidersExecuteSeededDiceTestAndExplainRules();
                Console.WriteLine("core-engine-tests: ok");
                return 0;
            }

            CapabilityDescriptorsEmitLocalizationKeys();
            Sr4RulesetExecutesDeterministicCapabilities();
            Sr5RulesetExecutesDeterministicCapabilities();
            Sr5CoreProvidersExecuteSeededDiceTestAndExplainRules();
            Sr6RulesetExecutesDeterministicCapabilities();
            SessionReplayDiagnosticsStayKeyed();
            SelectionAndFilterDisabledReasonsStayKeyed();
            SessionEventCompatibilityContractsRoundTripToCanonicalEnvelope();
            SessionApiObservabilityEnvelopeCarriesCorrelationAndTraceSeams();
            SessionOperationRecoveryContractsStayActionableAndDeterministic();
            RuntimeInspectorProjectsCapabilityAndCompatibilityKeys();
            RuntimeInspectorProjectionIsDeterministicAcrossPackAndBindingOrder();
            RuleProfileRegistryRuntimeLockCompileOrderAndProviderBindingsAreDeterministic();
            RuntimeLockDiffIsDeterministicAndParameterized();
            RuleEnvironmentStudioProjectionPublishesLifecycleDiffAndExplainContracts();
            RuleEnvironmentStudioProjectionPublishesFirstPinGuidance();
            RuleEnvironmentStudioProjectionPublishesClearGuidanceWhenRuntimeIsAlreadyPinned();
            RuleEnvironmentStudioProjectionPublishesExplainReceiptFloorWithoutWarnings();
            RuntimeFingerprintComputationIsStableAcrossOrderingVariance();
            AiExplainProjectionEmitsStructuredProvenance();
            AiExplainProjectionPrefersTraceContextOverMismatchedSessionContext();
            RuleProfileRegistryRuntimeLockCompileOrderIsDeterministicForSharedTransitiveDependencies();
            ContractGoldenJsonFixturesStayStable();
            ContractNormalizationFixturesStayStable();
            RepoBoundaryGuardsHostedContractsAndSharedContractOwnership();
            GuardrailPathMatchingResolvesPropertyIndirection();
            GuardrailPathMatchingResolvesItemAndImportedIndirection();
            GuardrailPathMatchingResolvesDirectoryBuildItemIndirection();
            GuardrailPathMatchingResolvesReferenceHintPathCoupling();
            ActiveCoreEngineSolutionStaysPurified();
            LegacyPluginCargoStaysOutsideActiveCoreBoundary();
            HardeningBacklogStaysMilestoneMapped();
            DesignMirrorVerificationStaysClosedWhenMirrorIsCurrent();
            DesignMirrorSyncRepairsStaleBundleAndClearsQueueRow();
            DesignMirrorVerificationAllowsSingleBoundedAuditRowForExactStaleBundle();
            DesignMirrorVerificationFailsClosedWhenAuditRowDoesNotMatchStaleBundle();
            DesignMirrorVerificationFailsClosedWhenDuplicateAuditRowsExist();
            DesignMirrorVerificationFailsClosedWhenUnexpectedProductMirrorFileRemains();
            LocalizationFallbackHelpersNormalizeLegacyContracts();
            SessionAndRuntimeCompatibilityProjectionsStayDeterministic();
            JournalProjectionIsDeterministicAndValidated();
            ValidationSummaryAndExplainHookCompositionStayDeterministic();
            ExplainValuePacketsStayDeterministicAndBounded();
            BuildLabOutputsAreDeterministicAndLocalized();
            BuildRouteProviderScaffoldUsesDeterministicBuildLabOutputs();
            BuildRouteGatewayUsesDeterministicBuildLabOutputs();
            BuildLabWorkspaceProjectionFactoryProjectsIntakeState();
            WorkspaceServiceRebindsBuildLabWorkspaceIds();
            LegacyChummer4FixtureCorpusImportsRoundTripThroughWorkspaceService();
            LegacyChummer5FixtureCorpusImportsRoundTripThroughWorkspaceService();
            LegacyRulesParityAudit.AssertLegacyRulesParity(GetLegacyFixtureDirectory(), GetSr4FixtureDirectory());
            HeroLabRulesParityAudit.AssertHeroLabImportsAndParity(GetHeroLabFixtureDirectory());
            ImportParityCertificationReceiptCoversLegacyAndAdjacentOracles();
            EngineProofPackReceiptCoversRequiredOracleSuitesAndBudgets();
            MasterIndexDeterministicReceiptsStayBoundToParityTargets();
            DenseWorkbenchAndWorkflowReceiptsStayDeterministic();
            Sr6CombatRoundActionEconomyPublishesAnchoredTurnLedgerProof();
            Sr6CombatRoundActionEconomyDowngradesWhenSourceAnchorReceiptsGoMissing();
            Sr6CombatRoundActionEconomyDowngradesWhenRequiredTurnLedgerAnchorsAreMissing();
            CampaignAdvanceReceiptsStayDeterministic();
            CampaignAdvanceReceiptsDowngradeWhenAdoptionOrSpoilerStateDrifts();
            CampaignAdvanceReceiptsStayReviewRequiredWhenConflictsRemain();
            CampaignAdvanceReceiptsMarkGoalAchievedWhenRewardAndDowntimeFinishProgress();
            ExportPrintSupplementAndRuleEnvironmentReceiptsStayDeterministic();
            WorkspaceExportPortabilityReceiptsCoverAllGovernedOutputLanes();
            BuildLabCreateSurfaceIsExposedAcrossRulesets();
            Sr4AndSr6CodecsExposeBuildLabSections();
            ContentInstallPreviewsEmitLocalizationKeys();
            NpcVaultRegistryEmitsCuratedPackets();
            OppositionPacketContractContractTests.Run();
            HubCatalogSurfacesNpcVaultPackets();
            RelationshipHeatSimulationStaysDeterministic();
            Console.WriteLine("core-engine-tests: ok");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void CapabilityDescriptorsEmitLocalizationKeys()
    {
        RulesetCapabilityDescriptor explicitDescriptor = new(
            CapabilityId: RulePackCapabilityIds.SessionQuickActions,
            InvocationKind: RulesetCapabilityInvocationKinds.Script,
            Title: "Session Quick Actions",
            Explainable: true,
            SessionSafe: true,
            DefaultGasBudget: new RulesetGasBudget(1_000, 5_000, 1_024),
            MaximumGasBudget: new RulesetGasBudget(2_000, 10_000, 2_048),
            TitleKey: "ruleset.capability.session.quick-actions.title",
            TitleParameters: []);
        RulesetCapabilityDescriptor fallbackDescriptor = new(
            CapabilityId: RulePackCapabilityIds.DeriveStat,
            InvocationKind: RulesetCapabilityInvocationKinds.Rule,
            Title: "Derived Stat Evaluation",
            Explainable: true,
            SessionSafe: false,
            DefaultGasBudget: new RulesetGasBudget(1_000, 5_000, 1_024));

        AssertEx.Equal(
            "ruleset.capability.session.quick-actions.title",
            RulesetCapabilityDescriptorLocalization.ResolveTitleKey(explicitDescriptor),
            "Explicit capability title keys should be preserved.");
        AssertEx.Equal(
            "ruleset.capability.derive.stat.title",
            RulesetCapabilityDescriptorLocalization.ResolveTitleKey(fallbackDescriptor),
            "Descriptors without an explicit title key should fall back to a capability-scoped key.");
        AssertEx.Equal(
            0,
            RulesetCapabilityDescriptorLocalization.ResolveTitleParameters(explicitDescriptor).Count,
            "Descriptors should expose deterministic title parameter collections.");
    }

    private static void Sr4RulesetExecutesDeterministicCapabilities()
    {
        Sr4RulesetPlugin sr4 = new();

        RulesetCapabilityInvocationResult ruleCapabilityResult = sr4.Capabilities
            .InvokeAsync(
                new RulesetCapabilityInvocationRequest(
                    CapabilityId: RulePackCapabilityIds.DeriveStat,
                    InvocationKind: RulesetCapabilityInvocationKinds.Rule,
                    Arguments:
                    [
                        new RulesetCapabilityArgument("baseValue", RulesetCapabilityBridge.FromObject(7)),
                        new RulesetCapabilityArgument("modifier", RulesetCapabilityBridge.FromObject(3))
                    ]),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        RulesetCapabilityInvocationResult scriptCapabilityResult = sr4.Capabilities
            .InvokeAsync(
                new RulesetCapabilityInvocationRequest(
                    CapabilityId: RulePackCapabilityIds.SessionQuickActions,
                    InvocationKind: RulesetCapabilityInvocationKinds.Script,
                    Arguments: []),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        RulesetRuleEvaluationResult adaptedRuleResult = sr4.Rules
            .EvaluateAsync(
                new RulesetRuleEvaluationRequest(
                    RuleId: RulePackCapabilityIds.DeriveStat,
                    Inputs: new Dictionary<string, object?> { ["baseValue"] = 7, ["modifier"] = 3 }),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        RulesetScriptExecutionResult adaptedScriptResult = sr4.Scripts
            .ExecuteAsync(
                new RulesetScriptExecutionRequest(
                    ScriptId: RulePackCapabilityIds.SessionQuickActions,
                    ScriptSource: "-- noop",
                    Inputs: new Dictionary<string, object?>()),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        AssertEx.True(ruleCapabilityResult.Success, "SR4 rule capability calls should execute through the deterministic host.");
        AssertEx.True(ruleCapabilityResult.Output is not null, "SR4 rule capability calls should return structured output.");
        AssertEx.Equal("sr4.rule.executed", ruleCapabilityResult.Diagnostics[0].MessageKey, "SR4 rule execution should expose a keyed deterministic-host diagnostic.");

        AssertEx.True(scriptCapabilityResult.Success, "SR4 script capability calls should execute through the deterministic host.");
        AssertEx.True(scriptCapabilityResult.Output is not null, "SR4 script capability calls should return structured output.");
        AssertEx.Equal("sr4.script.executed", scriptCapabilityResult.Diagnostics[0].MessageKey, "SR4 script execution should expose a keyed deterministic-host diagnostic.");

        AssertEx.True(adaptedRuleResult.Success, "SR4 rule adapter calls should execute through the deterministic capability host.");
        AssertEx.True(adaptedRuleResult.Outputs.Count > 0, "SR4 rule adapter calls should emit deterministic outputs.");
        AssertEx.True(
            adaptedRuleResult.Messages.Contains("SR4 deterministic derive-stat capability executed.", StringComparer.Ordinal),
            "SR4 rule adapter calls should surface deterministic-host diagnostics.");

        AssertEx.True(adaptedScriptResult.Success, "SR4 script adapter calls should execute through the deterministic capability host.");
        AssertEx.True(adaptedScriptResult.Outputs.Count > 0, "SR4 script adapter calls should emit deterministic outputs.");
        AssertEx.True(string.IsNullOrWhiteSpace(adaptedScriptResult.Error), "SR4 script adapter calls should not emit deterministic-host errors.");
    }

    private static void Sr5RulesetExecutesDeterministicCapabilities()
    {
        Sr5RulesetPlugin sr5 = new();

        RulesetCapabilityInvocationResult ruleCapabilityResult = sr5.Capabilities
            .InvokeAsync(
                new RulesetCapabilityInvocationRequest(
                    CapabilityId: RulePackCapabilityIds.DeriveStat,
                    InvocationKind: RulesetCapabilityInvocationKinds.Rule,
                    Arguments:
                    [
                        new RulesetCapabilityArgument("karma", RulesetCapabilityBridge.FromObject(12))
                    ]),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        RulesetCapabilityInvocationResult scriptCapabilityResult = sr5.Capabilities
            .InvokeAsync(
                new RulesetCapabilityInvocationRequest(
                    CapabilityId: RulePackCapabilityIds.SessionQuickActions,
                    InvocationKind: RulesetCapabilityInvocationKinds.Script,
                    Arguments:
                    [
                        new RulesetCapabilityArgument("nuyen", RulesetCapabilityBridge.FromObject(5_000))
                    ]),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        RulesetRuleEvaluationResult adaptedRuleResult = sr5.Rules
            .EvaluateAsync(
                new RulesetRuleEvaluationRequest(
                    RuleId: RulePackCapabilityIds.DeriveStat,
                    Inputs: new Dictionary<string, object?> { ["karma"] = 12 }),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        RulesetScriptExecutionResult adaptedScriptResult = sr5.Scripts
            .ExecuteAsync(
                new RulesetScriptExecutionRequest(
                    ScriptId: RulePackCapabilityIds.SessionQuickActions,
                    ScriptSource: "-- noop",
                    Inputs: new Dictionary<string, object?> { ["nuyen"] = 5_000 }),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        AssertEx.True(ruleCapabilityResult.Success, "SR5 rule capability calls should execute through the deterministic host.");
        AssertEx.True(ruleCapabilityResult.Output is not null, "SR5 rule capability calls should return structured output.");
        AssertEx.Equal("sr5.rule.executed", ruleCapabilityResult.Diagnostics[0].MessageKey, "SR5 rule execution should expose a keyed deterministic-host diagnostic.");

        AssertEx.True(scriptCapabilityResult.Success, "SR5 script capability calls should execute through the deterministic host.");
        AssertEx.True(scriptCapabilityResult.Output is not null, "SR5 script capability calls should return structured output.");
        AssertEx.Equal("sr5.script.executed", scriptCapabilityResult.Diagnostics[0].MessageKey, "SR5 script execution should expose a keyed deterministic-host diagnostic.");

        AssertEx.True(adaptedRuleResult.Success, "SR5 rule adapter calls should execute through the deterministic capability host.");
        AssertEx.True(adaptedRuleResult.Outputs.Count > 0, "SR5 rule adapter calls should emit deterministic outputs.");
        AssertEx.True(
            adaptedRuleResult.Messages.Contains("SR5 deterministic derive-stat capability executed.", StringComparer.Ordinal),
            "SR5 rule adapter calls should surface deterministic-host diagnostics.");

        AssertEx.True(adaptedScriptResult.Success, "SR5 script adapter calls should execute through the deterministic capability host.");
        AssertEx.True(adaptedScriptResult.Outputs.Count > 0, "SR5 script adapter calls should emit deterministic outputs.");
        AssertEx.True(string.IsNullOrWhiteSpace(adaptedScriptResult.Error), "SR5 script adapter calls should not emit deterministic-host errors.");
    }

    private static void Sr5CoreProvidersExecuteSeededDiceTestAndExplainRules()
    {
        SR5DiceRollResult roll = new SR5DiceProvider().Evaluate([1, 1, 1, 5, 6]);
        AssertEx.Equal(5, roll.DicePool, "SR5 dice provider should preserve the dice pool.");
        AssertEx.Equal(2, roll.Hits, "SR5 dice provider should count 5s and 6s as hits.");
        AssertEx.True(roll.Glitch, "SR5 dice provider should identify strictly more than half ones as a glitch.");
        AssertEx.True(!roll.CriticalGlitch, "SR5 dice provider should require zero hits for a critical glitch.");
        foreach (int[] dice in new int[][] { [], [1, 2], [1, 5], [1, 1, 2, 2], [1, 1, 5, 6] })
        {
            SR5DiceRollResult boundary = new SR5DiceProvider().Evaluate(dice);
            AssertEx.True(!boundary.Glitch && !boundary.CriticalGlitch,
                "SR5 empty pools and even ties must never glitch, with or without hits.");
        }

        SR5TestProvider tests = new();
        AssertEx.Equal(3, tests.BuyHits(13), "SR5 buy-hits should floor dice pool divided by four.");
        AssertEx.True(tests.SuccessTestSucceeds(3, 2), "SR5 success tests should pass when hits meet threshold.");
        AssertEx.Equal(2, tests.EvaluateOpposed(5, 3).NetHits, "SR5 opposed tests should expose net hits.");
        AssertEx.Equal(-4, tests.RetryPenalty(2), "SR5 retry penalties should remain deterministic.");

        SR5ExplainReceipt receipt = new SR5ExplainReceiptProvider().Create(
            "SR5DiceProvider",
            "sr5.dice.hit_faces",
            "implementation:Chummer.Rulesets.Sr5/Sr5CoreProviders.cs#SR5DiceProvider");
        AssertEx.True(receipt.PublicSafe, "SR5 explain receipts should be public-safe by default.");
        AssertEx.Equal("sr5.dice.hit_faces", receipt.RuleFactId, "SR5 explain receipts should retain the RuleFact id.");

        SR5StructuredProviderIndexReceipt gearReceipt = new SR5GearProvider().CreateStructuredIndexReceipt(
        [
            new SR5StructuredSourceFile("armor.xml", "sha256-armor", 289, new Dictionary<string, int> { ["armors"] = 202 }),
            new SR5StructuredSourceFile("bioware.xml", "sha256-bioware", 238, new Dictionary<string, int> { ["biowares"] = 213 }),
            new SR5StructuredSourceFile("cyberware.xml", "sha256-cyberware", 397, new Dictionary<string, int> { ["cyberwares"] = 362 }),
            new SR5StructuredSourceFile("gear.xml", "sha256-gear", 1674, new Dictionary<string, int> { ["gears"] = 1598 }),
            new SR5StructuredSourceFile("vehicles.xml", "sha256-vehicles", 638, new Dictionary<string, int> { ["vehicles"] = 380 }),
            new SR5StructuredSourceFile("weapons.xml", "sha256-weapons", 815, new Dictionary<string, int> { ["weapons"] = 632 })
        ]);
        AssertEx.True(gearReceipt.Valid, "SR5 gear provider should accept a complete structured equipment index.");
        AssertEx.True(gearReceipt.PublicSafeMetadataOnly, "SR5 gear index receipts should expose metadata only.");
        AssertEx.Equal(6, gearReceipt.Files.Count, "SR5 gear index should retain all accepted equipment files.");
        AssertEx.Equal(3_387, gearReceipt.RecordCount, "SR5 gear index should total container-level equipment records.");

        SR5StructuredProviderIndexReceipt characterCreationReceipt = new SR5CharacterCreationProvider().CreateStructuredIndexReceipt(
        [
            new SR5StructuredSourceFile("metatypes.xml", "sha256-metatypes", 25, new Dictionary<string, int> { ["metatypes"] = 21 }),
            new SR5StructuredSourceFile("priorities.xml", "sha256-priorities", 50, new Dictionary<string, int> { ["priorities"] = 45 }),
            new SR5StructuredSourceFile("qualities.xml", "sha256-qualities", 812, new Dictionary<string, int> { ["qualities"] = 803 }),
            new SR5StructuredSourceFile("skills.xml", "sha256-skills", 299, new Dictionary<string, int> { ["skills"] = 76, ["skillgroups"] = 15 })
        ]);
        AssertEx.True(characterCreationReceipt.Valid, "SR5 character creation provider should accept a complete structured creation index.");
        AssertEx.True(characterCreationReceipt.PublicSafeMetadataOnly, "SR5 character creation receipts should expose metadata only.");
        AssertEx.Equal(4, characterCreationReceipt.Files.Count, "SR5 character creation index should retain all accepted source files.");
        AssertEx.Equal(960, characterCreationReceipt.RecordCount, "SR5 character creation index should total container-level records.");

        SR5StructuredProviderIndexReceipt combatReceipt = new SR5CombatProvider().CreateStructuredIndexReceipt(
        [
            new SR5StructuredSourceFile("actions.xml", "sha256-actions", 260, new Dictionary<string, int> { ["actions"] = 260 }),
            new SR5StructuredSourceFile("armor.xml", "sha256-armor", 289, new Dictionary<string, int> { ["armors"] = 202 }),
            new SR5StructuredSourceFile("weapons.xml", "sha256-weapons", 815, new Dictionary<string, int> { ["weapons"] = 632 })
        ]);
        AssertEx.True(combatReceipt.Valid, "SR5 combat provider should accept actions, armor, and weapons indexes.");

        SR5StructuredProviderIndexReceipt magicReceipt = new SR5MagicProvider().CreateStructuredIndexReceipt(
        [
            new SR5StructuredSourceFile("mentors.xml", "sha256-mentors", 81, new Dictionary<string, int> { ["mentors"] = 81 }),
            new SR5StructuredSourceFile("spells.xml", "sha256-spells", 370, new Dictionary<string, int> { ["spells"] = 363 }),
            new SR5StructuredSourceFile("traditions.xml", "sha256-traditions", 136, new Dictionary<string, int> { ["traditions"] = 74, ["spirits"] = 57 })
        ]);
        AssertEx.True(magicReceipt.Valid, "SR5 magic provider should accept mentors, spells, and traditions indexes.");

        SR5StructuredProviderIndexReceipt matrixReceipt = new SR5MatrixProvider().CreateStructuredIndexReceipt(
        [
            new SR5StructuredSourceFile("complexforms.xml", "sha256-complexforms", 38, new Dictionary<string, int> { ["complexforms"] = 38 }),
            new SR5StructuredSourceFile("paragons.xml", "sha256-paragons", 10, new Dictionary<string, int> { ["mentors"] = 9 }),
            new SR5StructuredSourceFile("programs.xml", "sha256-programs", 76, new Dictionary<string, int> { ["programs"] = 71 })
        ]);
        AssertEx.True(matrixReceipt.Valid, "SR5 matrix provider should accept complex form, paragon, and program indexes.");

        SR5StructuredProviderIndexReceipt riggingReceipt = new SR5RiggingProvider().CreateStructuredIndexReceipt(
        [
            new SR5StructuredSourceFile("programs.xml", "sha256-programs", 76, new Dictionary<string, int> { ["programs"] = 71 }),
            new SR5StructuredSourceFile("vehicles.xml", "sha256-vehicles", 638, new Dictionary<string, int> { ["vehicles"] = 380, ["mods"] = 197 })
        ]);
        AssertEx.True(riggingReceipt.Valid, "SR5 rigging provider should accept vehicle and program indexes.");
    }

    private static void Sr6RulesetExecutesDeterministicCapabilities()
    {
        Sr6RulesetPlugin sr6 = new();

        RulesetCapabilityInvocationResult ruleCapabilityResult = sr6.Capabilities
            .InvokeAsync(
                new RulesetCapabilityInvocationRequest(
                    CapabilityId: RulePackCapabilityIds.DeriveStat,
                    InvocationKind: RulesetCapabilityInvocationKinds.Rule,
                    Arguments:
                    [
                        new RulesetCapabilityArgument("baseValue", RulesetCapabilityBridge.FromObject(11)),
                        new RulesetCapabilityArgument("modifier", RulesetCapabilityBridge.FromObject(2))
                    ]),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        RulesetCapabilityInvocationResult scriptCapabilityResult = sr6.Capabilities
            .InvokeAsync(
                new RulesetCapabilityInvocationRequest(
                    CapabilityId: RulePackCapabilityIds.SessionQuickActions,
                    InvocationKind: RulesetCapabilityInvocationKinds.Script,
                    Arguments: []),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        RulesetRuleEvaluationResult adaptedRuleResult = sr6.Rules
            .EvaluateAsync(
                new RulesetRuleEvaluationRequest(
                    RuleId: RulePackCapabilityIds.DeriveStat,
                    Inputs: new Dictionary<string, object?> { ["baseValue"] = 11, ["modifier"] = 2 }),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        RulesetScriptExecutionResult adaptedScriptResult = sr6.Scripts
            .ExecuteAsync(
                new RulesetScriptExecutionRequest(
                    ScriptId: RulePackCapabilityIds.SessionQuickActions,
                    ScriptSource: "-- noop",
                    Inputs: new Dictionary<string, object?>()),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        AssertEx.True(ruleCapabilityResult.Success, "SR6 rule capability calls should execute through the deterministic host.");
        AssertEx.True(ruleCapabilityResult.Output is not null, "SR6 rule capability calls should return structured output.");
        AssertEx.Equal("sr6.rule.executed", ruleCapabilityResult.Diagnostics[0].MessageKey, "SR6 rule execution should expose a keyed deterministic-host diagnostic.");

        AssertEx.True(scriptCapabilityResult.Success, "SR6 script capability calls should execute through the deterministic host.");
        AssertEx.True(scriptCapabilityResult.Output is not null, "SR6 script capability calls should return structured output.");
        AssertEx.Equal("sr6.script.executed", scriptCapabilityResult.Diagnostics[0].MessageKey, "SR6 script execution should expose a keyed deterministic-host diagnostic.");

        AssertEx.True(adaptedRuleResult.Success, "SR6 rule adapter calls should execute through the deterministic capability host.");
        AssertEx.True(adaptedRuleResult.Outputs.Count > 0, "SR6 rule adapter calls should emit deterministic outputs.");
        AssertEx.True(
            adaptedRuleResult.Messages.Contains("SR6 deterministic derive-stat capability executed.", StringComparer.Ordinal),
            "SR6 rule adapter calls should surface deterministic-host diagnostics.");

        AssertEx.True(adaptedScriptResult.Success, "SR6 script adapter calls should execute through the deterministic capability host.");
        AssertEx.True(adaptedScriptResult.Outputs.Count > 0, "SR6 script adapter calls should emit deterministic outputs.");
        AssertEx.True(string.IsNullOrWhiteSpace(adaptedScriptResult.Error), "SR6 script adapter calls should not emit deterministic-host errors.");
    }

    private static void SessionReplayDiagnosticsStayKeyed()
    {
        DefaultSessionOverlayProjectionService service = new();
        SessionOverlayProjection projection = service.Replay(
            overlayId: "overlay-1",
            characterId: "char-1",
            runtimeFingerprint: "sha256:test",
            events:
            [
                new SessionEventEnvelope(
                    EventId: "evt-2",
                    OverlayId: "overlay-1",
                    BaseCharacterVersion: new CharacterVersionReference("char-1", "ver-1", RulesetDefaults.Sr5, "sha256:test"),
                    DeviceId: "device-1",
                    ActorId: "actor-1",
                    Sequence: 2,
                    EventType: SessionOverlayEventKinds.TrackerIncrement,
                    Payload: new Dictionary<string, RulesetCapabilityValue>(StringComparer.Ordinal)
                    {
                        ["absoluteValue"] = RulesetCapabilityBridge.FromObject(2)
                    },
                    CreatedAtUtc: DateTimeOffset.UnixEpoch.AddSeconds(2)),
                new SessionEventEnvelope(
                    EventId: "evt-1",
                    OverlayId: "overlay-1",
                    BaseCharacterVersion: new CharacterVersionReference("char-1", "ver-1", RulesetDefaults.Sr5, "sha256:test"),
                    DeviceId: "device-1",
                    ActorId: "actor-1",
                    Sequence: 1,
                    EventType: SessionOverlayEventKinds.TrackerIncrement,
                    Payload: new Dictionary<string, RulesetCapabilityValue>(StringComparer.Ordinal),
                    CreatedAtUtc: DateTimeOffset.UnixEpoch.AddSeconds(1))
            ]);

        AssertEx.True(
            projection.Diagnostics.Any(diagnostic => string.Equals(diagnostic.MessageKey, "session.replay.absolute-write-blocked", StringComparison.Ordinal)),
            "Session replay should keep absolute-write diagnostics keyed.");
        AssertEx.True(
            projection.Diagnostics.Any(diagnostic => string.Equals(diagnostic.MessageKey, "session.replay.tracker.missing-id", StringComparison.Ordinal)),
            "Session replay should keep missing tracker identifiers keyed.");
    }

    private static void SelectionAndFilterDisabledReasonsStayKeyed()
    {
        DisabledReasonPayload disabledReason = new(
            ReasonKey: "ruleset.disabled.availability",
            ReasonParameters:
            [
                new RulesetExplainParameter("required", RulesetCapabilityBridge.FromObject(12)),
                new RulesetExplainParameter("actual", RulesetCapabilityBridge.FromObject(8))
            ]);
        FilterChoicesOutput filterOutput = new(
            EnabledIds: ["item-a"],
            DisabledReasons: new Dictionary<string, DisabledReasonPayload>(StringComparer.Ordinal)
            {
                ["item-b"] = disabledReason
            });
        SessionQuickActionOutput quickActionOutput = new(
            Allowed: false,
            DisabledReason: disabledReason,
            Diagnostics: []);
        SessionQuickActionDescriptor sessionAction = new(
            ActionId: "heal",
            Label: "Quick Heal",
            CapabilityId: RulePackCapabilityIds.SessionQuickActions,
            IsEnabled: false,
            DisabledReasonKey: "session.quick-action.cooldown",
            DisabledReasonParameters:
            [
                new RulesetExplainParameter("remaining", RulesetCapabilityBridge.FromObject(2))
            ]);
        HubProjectAction hubAction = new(
            ActionId: "apply",
            Label: "Apply",
            Kind: HubProjectActionKinds.Apply,
            Enabled: false,
            DisabledReasonKey: "hub.action.blocked.missing-runtime",
            DisabledReasonParameters:
            [
                new RulesetExplainParameter("runtimeFingerprint", RulesetCapabilityBridge.FromObject("sha256:missing"))
            ]);
        AiHubProjectActionProjection aiAction = new(
            ActionId: "apply",
            Label: "Apply",
            Kind: HubProjectActionKinds.Apply,
            Enabled: false,
            DisabledReasonKey: "hub.action.blocked.missing-runtime",
            DisabledReasonParameters:
            [
                new RulesetExplainParameter("runtimeFingerprint", RulesetCapabilityBridge.FromObject("sha256:missing"))
            ]);

        AssertEx.Equal(
            "ruleset.disabled.availability",
            DisabledReasonPayloadLocalization.ResolveReasonKey(filterOutput.DisabledReasons["item-b"]),
            "Filter choice disabled reasons should remain keyed.");
        AssertEx.Equal(
            "ruleset.disabled.availability",
            DisabledReasonPayloadLocalization.ResolveReasonKey(quickActionOutput.DisabledReason!),
            "Session quick-action capability outputs should remain keyed.");
        AssertEx.Equal(
            "session.quick-action.cooldown",
            SessionProjectionContractLocalization.ResolveDisabledReasonKey(sessionAction),
            "Session quick-action projections should resolve disabled reason keys.");
        AssertEx.Equal(
            "hub.action.blocked.missing-runtime",
            HubProjectDetailContractLocalization.ResolveDisabledReasonKey(hubAction),
            "Hub action projections should resolve disabled reason keys.");
        AssertEx.Equal(
            "hub.action.blocked.missing-runtime",
            AiHubProjectSearchContractLocalization.ResolveDisabledReasonKey(aiAction),
            "AI hub action projections should resolve disabled reason keys.");
        AssertEx.True(
            SessionProjectionContractLocalization.ResolveDisabledReasonParameters(sessionAction).Count == 1
            && HubProjectDetailContractLocalization.ResolveDisabledReasonParameters(hubAction).Count == 1
            && AiHubProjectSearchContractLocalization.ResolveDisabledReasonParameters(aiAction).Count == 1,
            "Disabled reason key payloads should preserve parameter envelopes across selection/filter projections.");
    }

    private static void SessionEventCompatibilityContractsRoundTripToCanonicalEnvelope()
    {
        CharacterVersionReference baseCharacterVersion = new("char-1", "ver-1", RulesetDefaults.Sr5, "sha256:test");
#pragma warning disable CS0618
        SessionEvent legacyEvent = new(
            EventId: "evt-legacy",
            OverlayId: "overlay-1",
            BaseCharacterVersion: baseCharacterVersion,
            DeviceId: "device-1",
            ActorId: "actor-1",
            Sequence: 7,
            EventType: SessionEventTypes.TrackerIncrement,
            PayloadJson: "{\"trackerId\":\"stun\",\"amount\":2}",
            CreatedAtUtc: DateTimeOffset.UnixEpoch.AddSeconds(7));

        SessionEventEnvelope envelope = legacyEvent.ToEnvelope();
        SessionEvent roundTrippedLegacy = SessionEvent.FromEnvelope(envelope);
#pragma warning restore CS0618

        AssertEx.Equal(
            SessionEventEnvelopeSchemas.SessionEventsVnext,
            envelope.Schema,
            "Canonical session event envelopes should publish the vNext schema marker.");
        AssertEx.Equal(
            "stun",
            envelope.Payload["trackerId"].StringValue,
            "Compatibility payload parsing should preserve string fields.");
        AssertEx.Equal(
            2L,
            envelope.Payload["amount"].IntegerValue.GetValueOrDefault(),
            "Compatibility payload parsing should preserve numeric fields.");
        AssertEx.Equal(
            "{\"trackerId\":\"stun\",\"amount\":2}",
            roundTrippedLegacy.PayloadJson,
            "Compatibility wrappers should round-trip canonical envelopes back to the legacy JSON payload shape.");
    }

    private static void SessionApiObservabilityEnvelopeCarriesCorrelationAndTraceSeams()
    {
        OwnerScope owner = new("owner-observability");
        const string operation = SessionApiOperations.ListCharacters;
        SessionOperationObservability observability = SessionApiObservability.Create(
            operation: operation,
            ownerId: owner.NormalizedValue,
            characterId: "char-obs",
            correlationId: "corr-123",
            traceId: "trace-123",
            tags: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["result"] = "implemented"
            });
        SessionApiResult<SessionCharacterCatalog> implemented = SessionApiResult<SessionCharacterCatalog>.Implemented(
            new SessionCharacterCatalog(Array.Empty<SessionCharacterListItem>()),
            observability);

        AssertEx.NotNull(implemented.Observability, "Implemented session responses should carry an observability envelope.");
        AssertEx.Equal("corr-123", implemented.Observability!.CorrelationId, "Session observability should preserve correlation ids.");
        AssertEx.Equal("trace-123", implemented.Observability.TraceId, "Session observability should preserve trace ids.");
        AssertEx.Equal(SessionObservabilityMetrics.OperationDurationMilliseconds, implemented.Observability.MetricName, "Session observability should expose a stable metrics seam name.");
        AssertEx.Equal(operation, implemented.Observability.Operation, "Session observability should preserve operation ids.");
        AssertEx.Equal(owner.NormalizedValue, implemented.Observability.OwnerId, "Session observability should preserve owner scope.");

        SessionNotImplementedReceipt receipt = new(
            Error: "session_not_implemented",
            Operation: operation,
            Message: "The dedicated session/mobile surface is not implemented yet.",
            OwnerId: owner.NormalizedValue,
            Observability: observability);
        SessionApiResult<SessionCharacterCatalog> notImplemented = SessionApiResult<SessionCharacterCatalog>.FromNotImplemented(receipt);

        AssertEx.NotNull(notImplemented.Observability, "Not-implemented session responses should still carry observability.");
        AssertEx.Equal("corr-123", notImplemented.Observability!.CorrelationId, "Not-implemented session responses should propagate correlation ids.");
    }

    private static void SessionOperationRecoveryContractsStayActionableAndDeterministic()
    {
        SessionOperationObservability observability = SessionApiObservability.Create(
            operation: SessionApiOperations.RefreshRuntimeBundle,
            ownerId: "owner-recovery",
            characterId: "char-recovery",
            correlationId: "corr-recovery",
            traceId: "trace-recovery",
            tags: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ruleset"] = "sr6",
                ["surface"] = "campaign-engine"
            });

        SessionOperationRecoveryContract ruleFailure = SessionOperationRecoveryContracts.RuleExecutionFailure(
            SessionApiOperations.RefreshRuntimeBundle,
            observability);
        SessionOperationThroughputGuardrail batchGuardrail =
            SessionOperationRecoveryContracts.CampaignEngineBatchGuardrail(
                SessionApiOperations.SyncCharacterLedger,
                maxBatchSize: 250,
                targetP95Latency: TimeSpan.FromSeconds(2),
                hardTimeout: TimeSpan.FromSeconds(15),
                maxAllocatedBytes: 64 * 1024 * 1024);
        SessionLongRunningOperationState cancelled = SessionOperationRecoveryContracts.RecoverableCancellation(
            operationId: "op-123",
            operation: SessionApiOperations.SyncCharacterLedger,
            resumeToken: "resume-token-123");

        AssertEx.Equal(
            SessionOperationFailureClasses.RuleExecutionFailure,
            ruleFailure.FailureClass,
            "Rule execution failures should expose a deterministic failure class.");
        AssertEx.Equal(
            SessionOperationRetryClasses.UseFallback,
            ruleFailure.RetryClass,
            "Rule execution failures should tell clients whether fallback is the safest path.");
        AssertEx.True(ruleFailure.Retriable, "Rule execution failures should remain retryable when the engine marks a safe path.");
        AssertEx.True(ruleFailure.FallbackAllowed, "Rule execution failures should expose fallback availability explicitly.");
        AssertEx.Equal(
            SessionOperationSafeActionIds.UseFallback,
            ruleFailure.PrimaryAction?.ActionId,
            "Rule execution failures should put the safest next action first.");
        AssertEx.Equal(
            "session.recovery.rule_execution_failure",
            SessionOperationRecoveryContracts.ResolveUserMessageKey(ruleFailure),
            "Recovery contracts should expose localization-safe user copy keys.");
        AssertEx.Equal(
            "corr-recovery",
            ruleFailure.Observability?.CorrelationId,
            "Recovery contracts should preserve the same correlation seam as the failed operation.");

        AssertEx.Equal(
            "campaign_engine_batch",
            batchGuardrail.BudgetClass,
            "Campaign-engine batch guardrails should publish a deterministic budget class.");
        AssertEx.Equal(250, batchGuardrail.MaxBatchSize, "Campaign-engine batch guardrails should expose max batch size.");
        AssertEx.Equal(
            SessionOperationThroughputMetrics.CampaignEngineBatchDurationMilliseconds,
            batchGuardrail.MetricName,
            "Campaign-engine batch guardrails should expose the metric seam used by release proof.");

        AssertEx.Equal(
            SessionLongRunningOperationStates.Cancelled,
            cancelled.State,
            "Cancelled long-running operations should use a stable state id.");
        AssertEx.True(cancelled.Recoverable, "Cancelled long-running operations should say whether user recovery is possible.");
        AssertEx.True(cancelled.Resumable, "Cancelled long-running operations should say whether resume is possible.");
        AssertEx.True(cancelled.RollbackAvailable, "Cancelled long-running operations should say whether rollback is available.");
        AssertEx.Equal(
            SessionOperationRetryClasses.Resume,
            cancelled.Recovery?.RetryClass,
            "Recoverable cancellation should map to the resume retry class.");
    }

    private static void RuntimeInspectorProjectsCapabilityAndCompatibilityKeys()
    {
        DefaultRuntimeInspectorService service = new(
            new RulesetPluginRegistry([new Sr5RulesetPlugin(), new Sr6RulesetPlugin()]),
            new RuleProfileRegistryServiceStub(CreateProfile()),
            new RulePackRegistryServiceStub(
            [
                new RulePackRegistryEntry(
                    new RulePackManifest(
                        PackId: "house-rules",
                        Version: "1.0.0",
                        Title: "House Rules",
                        Author: "GM",
                        Description: "Campaign overlay.",
                        Targets: [RulesetDefaults.Sr5],
                        EngineApiVersion: "rulepack-v1",
                        DependsOn: [],
                        ConflictsWith: [],
                        Visibility: ArtifactVisibilityModes.LocalOnly,
                        TrustTier: ArtifactTrustTiers.LocalOnly,
                        Assets: [],
                        Capabilities: [],
                        ExecutionPolicies: []),
                    new RulePackPublicationMetadata(
                        OwnerId: "local-single-user",
                        Visibility: ArtifactVisibilityModes.LocalOnly,
                        PublicationStatus: RulePackPublicationStatuses.Published,
                        Review: new RulePackReviewDecision(RulePackReviewStates.NotRequired),
                        Shares: []),
                    new ArtifactInstallState(ArtifactInstallStates.Installed))
            ]));

        RuntimeInspectorProjection? projection = service.GetProfileProjection(OwnerScope.LocalSingleUser, "official.sr5.core", RulesetDefaults.Sr5);

        AssertEx.NotNull(projection, "Runtime inspector should resolve the seeded profile.");
        RuntimeInspectorProjection resolvedProjection = projection!;
        IReadOnlyList<RuntimeInspectorCapabilityDescriptorProjection> capabilityDescriptors = resolvedProjection.CapabilityDescriptors ?? [];
        AssertEx.True(
            capabilityDescriptors.Any(descriptor =>
                string.Equals(descriptor.CapabilityId, RulePackCapabilityIds.DeriveStat, StringComparison.Ordinal)
                && string.Equals(descriptor.TitleKey, "ruleset.capability.derive.stat.title", StringComparison.Ordinal)),
            "Runtime inspector should surface capability title keys.");
        AssertEx.True(
            resolvedProjection.CompatibilityDiagnostics.Any(diagnostic =>
                string.Equals(diagnostic.MessageKey, "runtime.lock.compatibility.compatible", StringComparison.Ordinal)),
            "Runtime inspector should surface compatibility message keys.");
        AssertEx.True(
            resolvedProjection.CompatibilityDiagnostics.All(diagnostic =>
                string.Equals(diagnostic.Message, diagnostic.MessageKey, StringComparison.Ordinal)
                && diagnostic.MessageParameters is { Count: > 0 }),
            "Runtime inspector compatibility diagnostics should keep keyed message payloads.");
        AssertEx.True(
            resolvedProjection.Warnings.All(warning =>
                string.Equals(warning.Message, warning.MessageKey, StringComparison.Ordinal)
                && warning.MessageParameters is { Count: > 0 }),
            "Runtime inspector warnings should keep keyed message payloads.");
        AssertEx.True(
            resolvedProjection.MigrationPreview.All(item =>
                string.Equals(item.Summary, item.SummaryKey, StringComparison.Ordinal)
                && item.SummaryParameters is { Count: > 0 }),
            "Runtime inspector migration previews should keep keyed summary payloads.");
    }

    private static void RuntimeLockDiffIsDeterministicAndParameterized()
    {
        DefaultRuntimeLockDiffService service = new();
        ResolvedRuntimeLock before = new(
            RulesetId: RulesetDefaults.Sr5,
            ContentBundles:
            [
                new ContentBundleDescriptor(
                    BundleId: "official.sr5.base",
                    RulesetId: RulesetDefaults.Sr5,
                    Version: "schema-1",
                    Title: "SR5 Base",
                    Description: "Built-in base content.",
                    AssetPaths: ["lang/", "data/"])
            ],
            RulePacks:
            [
                new ArtifactVersionReference("house-rules", "1.0.0"),
                new ArtifactVersionReference("gm-overrides", "1.0.0")
            ],
            ProviderBindings: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [RulePackCapabilityIds.ValidateCharacter] = "house-rules/validate.character",
                [RulePackCapabilityIds.ContentCatalog] = "gm-overrides/content.catalog"
            },
            EngineApiVersion: "rulepack-v1",
            RuntimeFingerprint: "sha256:before");
        ResolvedRuntimeLock afterA = new(
            RulesetId: RulesetDefaults.Sr6,
            ContentBundles:
            [
                new ContentBundleDescriptor(
                    BundleId: "campaign.seattle",
                    RulesetId: RulesetDefaults.Sr6,
                    Version: "2026.03",
                    Title: "Seattle Campaign",
                    Description: "Campaign bundle.",
                    AssetPaths: ["data/", "media/"]),
                new ContentBundleDescriptor(
                    BundleId: "official.sr5.base",
                    RulesetId: RulesetDefaults.Sr5,
                    Version: "schema-1",
                    Title: "SR5 Base",
                    Description: "Built-in base content.",
                    AssetPaths: ["data/", "lang/"])
            ],
            RulePacks:
            [
                new ArtifactVersionReference("gm-overrides", "1.0.0"),
                new ArtifactVersionReference("seattle-tools", "2.0.0")
            ],
            ProviderBindings: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [RulePackCapabilityIds.ContentCatalog] = "seattle-tools/content.catalog",
                [RulePackCapabilityIds.ValidateCharacter] = "house-rules/validate.character.v2"
            },
            EngineApiVersion: "rulepack-v2",
            RuntimeFingerprint: "sha256:after-a");
        ResolvedRuntimeLock afterB = afterA with
        {
            ContentBundles =
            [
                afterA.ContentBundles[1],
                afterA.ContentBundles[0]
            ],
            RulePacks =
            [
                afterA.RulePacks[1],
                afterA.RulePacks[0]
            ],
            ProviderBindings = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [RulePackCapabilityIds.ValidateCharacter] = "house-rules/validate.character.v2",
                [RulePackCapabilityIds.ContentCatalog] = "seattle-tools/content.catalog"
            },
            RuntimeFingerprint = "sha256:after-b"
        };

        RuntimeLockDiffProjection diffA = service.Diff(before, afterA);
        RuntimeLockDiffProjection diffB = service.Diff(before, afterB);

        AssertEx.SequenceEqual(
            diffA.Changes.Select(ToComparableChange),
            diffB.Changes.Select(ToComparableChange),
            "Runtime-lock diffs should remain stable across input ordering.");
        AssertEx.True(
            diffA.Changes.All(change => change.ReasonParameters.Count > 0),
            "Runtime-lock diffs should carry structured reason parameters for every change.");
        AssertEx.SequenceEqual(
            diffA.Changes.Select(change => change.Kind),
            [
                RuntimeLockDiffChangeKinds.RulesetChanged,
                RuntimeLockDiffChangeKinds.EngineApiChanged,
                RuntimeLockDiffChangeKinds.ContentBundleAdded,
                RuntimeLockDiffChangeKinds.RulePackAdded,
                RuntimeLockDiffChangeKinds.RulePackRemoved,
                RuntimeLockDiffChangeKinds.ProviderBindingChanged,
                RuntimeLockDiffChangeKinds.ProviderBindingChanged
            ],
            "Runtime-lock diffs should emit changes in a deterministic kind order.");
    }

    private static void RuleEnvironmentStudioProjectionPublishesLifecycleDiffAndExplainContracts()
    {
        RuleProfileRegistryEntry profile = CreateProfile();
        RuntimeLockRegistryEntry currentRuntime = new(
            LockId: "runtime-lock-sha256-current",
            Owner: OwnerScope.LocalSingleUser,
            Title: "Current Campaign Runtime",
            Visibility: ArtifactVisibilityModes.LocalOnly,
            CatalogKind: RuntimeLockCatalogKinds.Saved,
            RuntimeLock: new ResolvedRuntimeLock(
                RulesetId: RulesetDefaults.Sr5,
                ContentBundles:
                [
                    new ContentBundleDescriptor(
                        BundleId: "official.sr5.base",
                        RulesetId: RulesetDefaults.Sr5,
                        Version: "schema-1",
                        Title: "SR5 Base",
                        Description: "Built-in base content.",
                        AssetPaths: ["data/", "lang/"]),
                    new ContentBundleDescriptor(
                        BundleId: "campaign.seattle",
                        RulesetId: RulesetDefaults.Sr5,
                        Version: "2026.05",
                        Title: "Seattle Campaign",
                        Description: "Campaign additions.",
                        AssetPaths: ["campaign/", "lang/"])
                ],
                RulePacks:
                [
                    new ArtifactVersionReference("house-rules", "1.0.0"),
                    new ArtifactVersionReference("gm-overrides", "1.0.0")
                ],
                ProviderBindings: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [RulePackCapabilityIds.ContentCatalog] = "gm-overrides/content.catalog"
                },
                EngineApiVersion: "rulepack-v1",
                RuntimeFingerprint: "runtime-lock-sha256-current"),
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            Description: "Current runtime pinned on the workspace.",
            Install: new ArtifactInstallState(
                State: ArtifactInstallStates.Pinned,
                InstalledAtUtc: DateTimeOffset.UtcNow,
                InstalledTargetKind: RuleProfileApplyTargetKinds.Workspace,
                InstalledTargetId: "workspace-7",
                RuntimeFingerprint: "runtime-lock-sha256-current"));
        DefaultRuleEnvironmentStudioService service = CreateRuleEnvironmentStudioService(profile, [currentRuntime]);

        RuleEnvironmentStudioProjection? projection = service.GetProfileProjection(
            OwnerScope.LocalSingleUser,
            profile.Manifest.ProfileId,
            new RuleProfileApplyTarget(RuleProfileApplyTargetKinds.Workspace, "workspace-7"),
            RulesetDefaults.Sr5);

        AssertEx.NotNull(projection, "Rule-environment studio projection should resolve the seeded profile.");
        AssertEx.Equal(
            RuntimeInspectorPromotionStages.Published,
            projection!.Lifecycle.CurrentStage,
            "Stable rule profiles should project the published lifecycle stage.");
        AssertEx.Equal(
            RuleEnvironmentStudioDiffStatuses.RequiresReview,
            projection.Diff.Status,
            "Pinned runtime drift should force a rule-environment review state.");
        AssertEx.Equal(
            "runtime-lock-sha256-current",
            projection.Diff.CurrentRuntimeFingerprint,
            "Rule-environment studio projection should publish the current pinned runtime fingerprint.");
        AssertEx.Equal(
            "runtime-lock-sha256",
            projection.Diff.DesiredRuntimeFingerprint,
            "Rule-environment studio projection should publish the desired runtime fingerprint.");
        AssertEx.True(
            projection.Diff.Delta is { Changes.Count: > 0 },
            "Runtime drift should produce a deterministic before/after diff receipt.");
        AssertEx.SequenceEqual(
            projection.ExplainReceipt.RequiredCoverageKinds,
            [
                ExplainValuePacketCoverageKinds.BeforeAfterDelta,
                ExplainValuePacketCoverageKinds.MechanicalResult,
                ExplainValuePacketCoverageKinds.SourceAnchor,
                ExplainValuePacketCoverageKinds.Warning
            ],
            "Explain receipt requirements should stay deterministic and include delta plus warning coverage when the environment changed.");
        AssertEx.Equal(
            DefaultExplainValuePacketService.MaxCounterfactuals,
            projection.ExplainReceipt.CounterfactualLimit,
            "Rule-environment studio explain receipts should expose the engine counterfactual bound.");
        AssertEx.Equal(
            "ruleenvironment.studio.explain.engine-truth",
            projection.ExplainReceipt.SummaryKey,
            "Rule-environment studio explain receipts should stay pinned to engine-truth localization keys.");
        AssertEx.Equal(
            RuleEnvironmentStudioDiffStatuses.RequiresReview,
            projection.ExplainReceipt.DiffStatus,
            "Explain receipts should publish the review posture directly.");
        AssertEx.Equal(
            RuntimeInspectorPromotionStages.Published,
            projection.ExplainReceipt.CurrentStage,
            "Explain receipts should publish the current lifecycle stage directly.");
        AssertEx.Equal(
            RuntimeInspectorPromotionStages.Published,
            projection.ExplainReceipt.PromotionTargetStage,
            "Explain receipts should publish the promotion target stage directly.");
    }

    private static void RuleEnvironmentStudioProjectionPublishesFirstPinGuidance()
    {
        RuleProfileRegistryEntry profile = CreateProfile();
        DefaultRuleEnvironmentStudioService service = CreateRuleEnvironmentStudioService(profile, []);

        RuleEnvironmentStudioProjection? projection = service.GetProfileProjection(
            OwnerScope.LocalSingleUser,
            profile.Manifest.ProfileId,
            new RuleProfileApplyTarget(RuleProfileApplyTargetKinds.Workspace, "workspace-11"),
            RulesetDefaults.Sr5);

        AssertEx.NotNull(projection, "Rule-environment studio projection should resolve first-pin previews.");
        AssertEx.Equal(
            RuleEnvironmentStudioDiffStatuses.FirstPin,
            projection!.Diff.Status,
            "Missing current runtime should project the first-pin lifecycle.");
        AssertEx.Equal(
            "ruleenvironment.studio.diff.first-pin",
            projection.Diff.SummaryKey,
            "First-pin projections should stay keyed for downstream localization.");
        AssertEx.True(
            projection.Diff.Delta is null,
            "First-pin projections should not fabricate a before/after delta when no current runtime exists.");
        AssertEx.True(
            !projection.ExplainReceipt.DeltaIncluded,
            "First-pin explain receipts should not claim before/after coverage.");
        AssertEx.Equal(
            RuleEnvironmentStudioDiffStatuses.FirstPin,
            projection.ExplainReceipt.DiffStatus,
            "First-pin explain receipts should publish the first-pin diff posture directly.");
        AssertEx.SequenceEqual(
            projection.ExplainReceipt.RequiredCoverageKinds,
            [
                ExplainValuePacketCoverageKinds.MechanicalResult,
                ExplainValuePacketCoverageKinds.SourceAnchor,
                ExplainValuePacketCoverageKinds.Warning
            ],
            "First-pin explain receipts should collapse to the engine-truth minimum coverage.");
    }

    private static void RuleEnvironmentStudioProjectionPublishesClearGuidanceWhenRuntimeIsAlreadyPinned()
    {
        RuleProfileRegistryEntry profile = CreateProfile();
        RuntimeLockRegistryEntry currentRuntime = new(
            LockId: "runtime-lock-sha256-current",
            Owner: OwnerScope.LocalSingleUser,
            Title: "Current Workspace Runtime",
            Visibility: ArtifactVisibilityModes.LocalOnly,
            CatalogKind: RuntimeLockCatalogKinds.Saved,
            RuntimeLock: profile.Manifest.RuntimeLock,
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            Description: "Pinned runtime already matches the desired environment.",
            Install: new ArtifactInstallState(
                State: ArtifactInstallStates.Pinned,
                InstalledAtUtc: DateTimeOffset.UtcNow,
                InstalledTargetKind: RuleProfileApplyTargetKinds.Workspace,
                InstalledTargetId: "workspace-7",
                RuntimeFingerprint: profile.Manifest.RuntimeLock.RuntimeFingerprint));
        DefaultRuleEnvironmentStudioService service = CreateRuleEnvironmentStudioService(profile, [currentRuntime]);

        RuleEnvironmentStudioProjection? projection = service.GetProfileProjection(
            OwnerScope.LocalSingleUser,
            profile.Manifest.ProfileId,
            new RuleProfileApplyTarget(RuleProfileApplyTargetKinds.Workspace, "workspace-7"),
            RulesetDefaults.Sr5);

        AssertEx.NotNull(projection, "Rule-environment studio projection should resolve unchanged runtimes.");
        AssertEx.Equal(
            RuleEnvironmentStudioDiffStatuses.Clear,
            projection!.Diff.Status,
            "Matching runtimes should resolve the clear diff state.");
        AssertEx.Equal(
            "ruleenvironment.studio.diff.clear",
            projection.Diff.SummaryKey,
            "Clear projections should stay keyed for downstream localization.");
        AssertEx.True(
            projection.Diff.Delta is { Changes.Count: 0 },
            "Matching runtimes should still expose a deterministic empty diff projection.");
        AssertEx.True(
            !projection.ExplainReceipt.DeltaIncluded,
            "Clear explain receipts should not require before/after coverage.");
        AssertEx.Equal(
            RuleEnvironmentStudioDiffStatuses.Clear,
            projection.ExplainReceipt.DiffStatus,
            "Clear explain receipts should publish the no-op diff posture directly.");
        AssertEx.SequenceEqual(
            projection.ExplainReceipt.RequiredCoverageKinds,
            [
                ExplainValuePacketCoverageKinds.MechanicalResult,
                ExplainValuePacketCoverageKinds.SourceAnchor,
                ExplainValuePacketCoverageKinds.Warning
            ],
            "Clear explain receipts should collapse to the engine-truth minimum coverage.");
    }

    private static void RuleEnvironmentStudioProjectionPublishesExplainReceiptFloorWithoutWarnings()
    {
        RuleProfileRegistryEntry profile = CreateProfile() with
        {
            Publication = new RuleProfilePublicationMetadata(
                OwnerId: "local-single-user",
                Visibility: ArtifactVisibilityModes.Public,
                PublicationStatus: RuleProfilePublicationStatuses.Published,
                Review: new RulePackReviewDecision(RulePackReviewStates.NotRequired),
                Shares: [],
                PublishedAtUtc: DateTimeOffset.UnixEpoch)
        };
        RuntimeLockRegistryEntry currentRuntime = new(
            LockId: "runtime-lock-sha256",
            Owner: OwnerScope.LocalSingleUser,
            Title: "Published Workspace Runtime",
            Visibility: ArtifactVisibilityModes.Public,
            CatalogKind: RuntimeLockCatalogKinds.Published,
            RuntimeLock: profile.Manifest.RuntimeLock,
            UpdatedAtUtc: DateTimeOffset.UnixEpoch,
            Description: "Published runtime already matches the desired environment.",
            Install: new ArtifactInstallState(
                State: ArtifactInstallStates.Pinned,
                InstalledAtUtc: DateTimeOffset.UnixEpoch,
                InstalledTargetKind: RuleProfileApplyTargetKinds.Workspace,
                InstalledTargetId: "workspace-21",
                RuntimeFingerprint: profile.Manifest.RuntimeLock.RuntimeFingerprint));
        DefaultRuleEnvironmentStudioService service = CreateRuleEnvironmentStudioService(profile, [currentRuntime]);

        RuleEnvironmentStudioProjection? projection = service.GetProfileProjection(
            OwnerScope.LocalSingleUser,
            profile.Manifest.ProfileId,
            new RuleProfileApplyTarget(RuleProfileApplyTargetKinds.Workspace, "workspace-21"),
            RulesetDefaults.Sr5);

        AssertEx.NotNull(projection, "Rule-environment studio projection should resolve published no-warning runtimes.");
        AssertEx.Equal(
            RuleEnvironmentStudioExplainSources.Engine,
            projection!.ExplainReceipt.SourceKind,
            "Rule-environment studio explain receipts should stay sourced from the engine.");
        AssertEx.Equal(
            CalculationReportPrivacyModes.SupportCase,
            projection.ExplainReceipt.PrivacyMode,
            "Rule-environment studio explain receipts should keep the support-case privacy floor.");
        AssertEx.True(
            projection.ExplainReceipt.EngineTruthRequired,
            "Rule-environment studio explain receipts should fail closed on engine truth.");
        AssertEx.True(
            projection.ExplainReceipt.SourceAnchorsRequired,
            "Rule-environment studio explain receipts should fail closed on source anchors.");
        AssertEx.Equal(
            RuleEnvironmentStudioDiffStatuses.Clear,
            projection.ExplainReceipt.DiffStatus,
            "No-warning explain receipts should still publish the clear diff posture.");
        AssertEx.Equal(
            RuntimeInspectorPromotionStages.Published,
            projection.ExplainReceipt.CurrentStage,
            "No-warning explain receipts should publish the current lifecycle stage.");
        AssertEx.Equal(
            RuntimeInspectorPromotionStages.Published,
            projection.ExplainReceipt.PromotionTargetStage,
            "No-warning explain receipts should publish the promotion target stage.");
        AssertEx.True(
            !projection.ExplainReceipt.DeltaIncluded,
            "Matching published runtimes should not claim before/after delta coverage.");
        AssertEx.SequenceEqual(
            projection.ExplainReceipt.RequiredCoverageKinds,
            [
                ExplainValuePacketCoverageKinds.MechanicalResult,
                ExplainValuePacketCoverageKinds.SourceAnchor
            ],
            "No-warning explain receipts should collapse to the mechanical-result and source-anchor floor.");
        AssertEx.Equal(
            9,
            projection.ExplainReceipt.SummaryParameters.Count,
            "Rule-environment studio explain receipts should keep a deterministic parameter envelope.");
        AssertEx.Equal(
            RuleEnvironmentStudioDiffStatuses.Clear,
            projection.ExplainReceipt.SummaryParameters.Single(parameter => string.Equals(parameter.Name, "diffStatus", StringComparison.Ordinal)).Value.StringValue,
            "No-warning explain receipts should publish the diff status inside the summary envelope.");
        AssertEx.Equal(
            RuntimeInspectorPromotionStages.Published,
            projection.ExplainReceipt.SummaryParameters.Single(parameter => string.Equals(parameter.Name, "currentStage", StringComparison.Ordinal)).Value.StringValue,
            "No-warning explain receipts should publish the lifecycle stage inside the summary envelope.");
        AssertEx.Equal(
            RuntimeInspectorPromotionStages.Published,
            projection.ExplainReceipt.SummaryParameters.Single(parameter => string.Equals(parameter.Name, "promotionTargetStage", StringComparison.Ordinal)).Value.StringValue,
            "No-warning explain receipts should publish the promotion target stage inside the summary envelope.");
        AssertEx.Equal(
            0,
            projection.ExplainReceipt.SummaryParameters.Single(parameter => string.Equals(parameter.Name, "warningCount", StringComparison.Ordinal)).Value.IntegerValue,
            "No-warning explain receipts should publish a zero warning count.");
        AssertEx.Equal(
            false,
            projection.ExplainReceipt.SummaryParameters.Single(parameter => string.Equals(parameter.Name, "deltaIncluded", StringComparison.Ordinal)).Value.BooleanValue,
            "No-warning explain receipts should publish that delta coverage is absent.");
    }

    private static void RuntimeFingerprintComputationIsStableAcrossOrderingVariance()
    {
        DefaultRuntimeFingerprintService service = new();
        IReadOnlyList<ContentBundleDescriptor> contentBundlesA =
        [
            new ContentBundleDescriptor(
                BundleId: "official.sr5.base",
                RulesetId: RulesetDefaults.Sr5,
                Version: "schema-1",
                Title: "SR5 Base",
                Description: "Canonical base bundle.",
                AssetPaths: ["assets/media.json", "assets/metadata.json"]),
            new ContentBundleDescriptor(
                BundleId: "official.sr6.base",
                RulesetId: RulesetDefaults.Sr6,
                Version: "schema-2",
                Title: "SR6 Base",
                Description: "Campaign variant.",
                AssetPaths: ["assets/metadata.json", "assets/media.json"])
        ];
        IReadOnlyList<ContentBundleDescriptor> contentBundlesB =
        [
            new ContentBundleDescriptor(
                BundleId: "official.sr6.base",
                RulesetId: RulesetDefaults.Sr6,
                Version: "schema-2",
                Title: "SR6 Base",
                Description: "Campaign variant.",
                AssetPaths: ["assets/media.json", "assets/metadata.json"]),
            new ContentBundleDescriptor(
                BundleId: "official.sr5.base",
                RulesetId: RulesetDefaults.Sr5,
                Version: "schema-1",
                Title: "SR5 Base",
                Description: "Canonical base bundle.",
                AssetPaths: ["assets/media.json", "assets/metadata.json"])
        ];
        IReadOnlyList<RulePackRegistryEntry> rulePacksA =
        [
            new RulePackRegistryEntry(
                new RulePackManifest(
                    PackId: "house-alpha",
                    Version: "1.0.0",
                    Title: "House Alpha",
                    Author: "GM",
                    Description: "Test pack A.",
                    Targets: [RulesetDefaults.Sr6, RulesetDefaults.Sr5],
                    EngineApiVersion: "rulepack-v1",
                    DependsOn:
                    [
                        new ArtifactVersionReference("dependency-beta", "2.0.0"),
                        new ArtifactVersionReference("dependency-alpha", "1.0.0")
                    ],
                    ConflictsWith: [new ArtifactVersionReference("conflict-zeta", "3.0.0")],
                    Visibility: ArtifactVisibilityModes.LocalOnly,
                    TrustTier: ArtifactTrustTiers.LocalOnly,
                    Assets:
                    [
                        new RulePackAssetDescriptor("luacode", "add-provider", "assets/lua/alpha.lua", "sha256:alpha"),
                        new RulePackAssetDescriptor("config", "merge-catalog", "assets/catalog.xml", "sha256:catalog"),
                        new RulePackAssetDescriptor("luacode", "add-provider", "assets/lua/alpha-core.lua", "sha256:alpha-core")
                    ],
                    Capabilities:
                    [
                        new RulePackCapabilityDescriptor(RulePackCapabilityIds.DeriveAttributeLimit, "luacode", "add-provider", Explainable: true, SessionSafe: true),
                        new RulePackCapabilityDescriptor(RulePackCapabilityIds.ValidateCharacter, "luacode", "add-provider", Explainable: true),
                        new RulePackCapabilityDescriptor(RulePackCapabilityIds.ContentCatalog, "json", "merge-catalog", SessionSafe: true)
                    ],
                    ExecutionPolicies:
                    [
                        new RulePackExecutionPolicyHint(
                            Environment: RulePackExecutionEnvironments.DesktopLocal,
                            PolicyMode: RulePackExecutionPolicyModes.Allow,
                            MinimumTrustTier: ArtifactTrustTiers.LocalOnly,
                            AllowedAssetModes: ["merge-catalog", "add-provider"])
                    ]),
                new RulePackPublicationMetadata(
                    OwnerId: "local-single-user",
                    Visibility: ArtifactVisibilityModes.LocalOnly,
                    PublicationStatus: RulePackPublicationStatuses.Published,
                    Review: new RulePackReviewDecision(RulePackReviewStates.NotRequired),
                    Shares: []),
                new ArtifactInstallState(ArtifactInstallStates.Available)),
            new RulePackRegistryEntry(
                new RulePackManifest(
                    PackId: "house-zeta",
                    Version: "1.0.0",
                    Title: "House Zeta",
                    Author: "GM",
                    Description: "Test pack B.",
                    Targets: [RulesetDefaults.Sr5],
                    EngineApiVersion: "rulepack-v1",
                    DependsOn:
                    [
                        new ArtifactVersionReference("dependency-alpha", "1.0.0"),
                        new ArtifactVersionReference("dependency-gamma", "1.1.0")
                    ],
                    ConflictsWith: [new ArtifactVersionReference("conflict-beta", "2.0.0")],
                    Visibility: ArtifactVisibilityModes.LocalOnly,
                    TrustTier: ArtifactTrustTiers.LocalOnly,
                    Assets:
                    [
                        new RulePackAssetDescriptor("json", "merge-catalog", "assets/catalog-zeta.json", "sha256:zeta"),
                        new RulePackAssetDescriptor("luacode", "add-provider", "assets/lua/zeta.lua", "sha256:zeta")
                    ],
                    Capabilities:
                    [
                        new RulePackCapabilityDescriptor(RulePackCapabilityIds.SessionQuickActions, "luacode", "add-provider"),
                        new RulePackCapabilityDescriptor(RulePackCapabilityIds.BuildLabRecommendation, "json", "append-provider")
                    ],
                    ExecutionPolicies:
                    [
                        new RulePackExecutionPolicyHint(
                            Environment: RulePackExecutionEnvironments.HostedServer,
                            PolicyMode: RulePackExecutionPolicyModes.ReviewRequired,
                            MinimumTrustTier: ArtifactTrustTiers.LocalOnly,
                            AllowedAssetModes: ["add-provider", "append-provider"])
                    ]),
                new RulePackPublicationMetadata(
                    OwnerId: "local-single-user",
                    Visibility: ArtifactVisibilityModes.LocalOnly,
                    PublicationStatus: RulePackPublicationStatuses.Published,
                    Review: new RulePackReviewDecision(RulePackReviewStates.NotRequired),
                    Shares: []),
                new ArtifactInstallState(ArtifactInstallStates.Installed))
        ];
        IReadOnlyList<RulePackRegistryEntry> rulePacksB =
        [
            new RulePackRegistryEntry(
                rulePacksA[1].Manifest,
                new RulePackPublicationMetadata(
                    OwnerId: "local-single-user",
                    Visibility: ArtifactVisibilityModes.LocalOnly,
                    PublicationStatus: RulePackPublicationStatuses.Published,
                    Review: new RulePackReviewDecision(RulePackReviewStates.NotRequired),
                    Shares: []),
                new ArtifactInstallState(ArtifactInstallStates.Installed)),
            new RulePackRegistryEntry(
                rulePacksA[0].Manifest,
                new RulePackPublicationMetadata(
                    OwnerId: "local-single-user",
                    Visibility: ArtifactVisibilityModes.LocalOnly,
                    PublicationStatus: RulePackPublicationStatuses.Published,
                    Review: new RulePackReviewDecision(RulePackReviewStates.NotRequired),
                    Shares: []),
                new ArtifactInstallState(ArtifactInstallStates.Available))
        ];
        IReadOnlyDictionary<string, string> providerBindingsA = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [RulePackCapabilityIds.DeriveAttributeLimit] = "house-alpha/derive.attribute-limit",
            [RulePackCapabilityIds.ValidateCharacter] = "house-zeta/validate.character",
            [RulePackCapabilityIds.ContentCatalog] = "house-zeta/content.catalog",
            [RulePackCapabilityIds.BuildLabRecommendation] = "house-alpha/buildlab.recommendation"
        };
        IReadOnlyDictionary<string, string> providerBindingsB = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [RulePackCapabilityIds.ContentCatalog] = "house-zeta/content.catalog",
            [RulePackCapabilityIds.BuildLabRecommendation] = "house-alpha/buildlab.recommendation",
            [RulePackCapabilityIds.ValidateCharacter] = "house-zeta/validate.character",
            [RulePackCapabilityIds.DeriveAttributeLimit] = "house-alpha/derive.attribute-limit"
        };
        IReadOnlyDictionary<string, string> abiVersionsA = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [RulePackCapabilityIds.SessionQuickActions] = "derive-v3|out-v1",
            [RulePackCapabilityIds.ContentCatalog] = "cfg-v1|cfg-out-v1",
            [RulePackCapabilityIds.DeriveAttributeLimit] = "lim-v2|lim-out-v2"
        };
        IReadOnlyDictionary<string, string> abiVersionsB = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [RulePackCapabilityIds.DeriveAttributeLimit] = "lim-v2|lim-out-v2",
            [RulePackCapabilityIds.SessionQuickActions] = "derive-v3|out-v1",
            [RulePackCapabilityIds.ContentCatalog] = "cfg-v1|cfg-out-v1"
        };

        string fingerprintA = service.ComputeResolvedRuntimeFingerprint(
            RulesetDefaults.Sr5,
            contentBundlesA,
            rulePacksA,
            providerBindingsA,
            "rulepack-v1",
            abiVersionsA);
        string fingerprintB = service.ComputeResolvedRuntimeFingerprint(
            RulesetDefaults.Sr5,
            contentBundlesB,
            rulePacksB,
            providerBindingsB,
            "rulepack-v1",
            abiVersionsB);
        string fingerprintC = service.ComputeResolvedRuntimeFingerprint(
            RulesetDefaults.Sr5,
            contentBundlesA,
            rulePacksA,
            providerBindingsA,
            "rulepack-v1",
            abiVersionsB);

        AssertEx.Equal(fingerprintA, fingerprintB, "Runtime fingerprint should be stable when equivalent inputs are reordered.");
        AssertEx.Equal(fingerprintA, fingerprintC, "Runtime fingerprint should be stable when ABI map ordering changes.");
    }

    private static void RuntimeInspectorProjectionIsDeterministicAcrossPackAndBindingOrder()
    {
        DefaultRuntimeInspectorService service = new(
            new RulesetPluginRegistry([new Sr5RulesetPlugin()]),
            new RuleProfileRegistryServiceStub(
            [
                CreateDeterministicInspectorProfile(
                    "deterministic-a",
                    [
                        new RuleProfilePackSelection(new ArtifactVersionReference("house-rules", "1.0.0"), Required: true, EnabledByDefault: true),
                        new RuleProfilePackSelection(new ArtifactVersionReference("house", "1.0.0"), Required: false, EnabledByDefault: true),
                        new RuleProfilePackSelection(new ArtifactVersionReference("missing-zeta", "1.0.0"), Required: false, EnabledByDefault: false),
                        new RuleProfilePackSelection(new ArtifactVersionReference("missing-alpha", "1.0.0"), Required: false, EnabledByDefault: false)
                    ],
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [RulePackCapabilityIds.ValidateCharacter] = "house-rules/validate.character",
                        [RulePackCapabilityIds.ContentCatalog] = "house-rules/content.catalog"
                    }),
                CreateDeterministicInspectorProfile(
                    "deterministic-b",
                    [
                        new RuleProfilePackSelection(new ArtifactVersionReference("missing-alpha", "1.0.0"), Required: false, EnabledByDefault: false),
                        new RuleProfilePackSelection(new ArtifactVersionReference("house", "1.0.0"), Required: false, EnabledByDefault: true),
                        new RuleProfilePackSelection(new ArtifactVersionReference("missing-zeta", "1.0.0"), Required: false, EnabledByDefault: false),
                        new RuleProfilePackSelection(new ArtifactVersionReference("house-rules", "1.0.0"), Required: true, EnabledByDefault: true)
                    ],
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [RulePackCapabilityIds.ContentCatalog] = "house-rules/content.catalog",
                        [RulePackCapabilityIds.ValidateCharacter] = "house-rules/validate.character"
                    })
            ]),
            new RulePackRegistryServiceStub(
            [
                CreateRulePackEntry(
                    packId: "house-rules",
                    capabilities:
                    [
                        new RulePackCapabilityDescriptor(RulePackCapabilityIds.ValidateCharacter, RulePackAssetKinds.Lua, RulePackAssetModes.AddProvider),
                        new RulePackCapabilityDescriptor(RulePackCapabilityIds.ContentCatalog, RulePackAssetKinds.Xml, RulePackAssetModes.MergeCatalog)
                    ]),
                CreateRulePackEntry(
                    packId: "house",
                    capabilities:
                    [
                        new RulePackCapabilityDescriptor(RulePackCapabilityIds.SessionQuickActions, RulePackAssetKinds.Lua, RulePackAssetModes.AddProvider)
                    ])
            ]));

        RuntimeInspectorProjection? projectionA = service.GetProfileProjection(OwnerScope.LocalSingleUser, "deterministic-a", RulesetDefaults.Sr5);
        RuntimeInspectorProjection? projectionB = service.GetProfileProjection(OwnerScope.LocalSingleUser, "deterministic-b", RulesetDefaults.Sr5);

        AssertEx.NotNull(projectionA, "Runtime inspector should resolve the first deterministic profile.");
        AssertEx.NotNull(projectionB, "Runtime inspector should resolve the second deterministic profile.");

        AssertEx.SequenceEqual(
            projectionA!.ResolvedRulePacks.Select(static pack => pack.RulePack.Id),
            projectionB!.ResolvedRulePacks.Select(static pack => pack.RulePack.Id),
            "Runtime inspector should sort resolved RulePacks deterministically.");
        AssertEx.SequenceEqual(
            projectionA.ResolvedRulePacks.Select(static pack => string.Join(",", pack.CapabilityIds)),
            projectionB.ResolvedRulePacks.Select(static pack => string.Join(",", pack.CapabilityIds)),
            "Runtime inspector should sort RulePack capability ids deterministically.");
        AssertEx.SequenceEqual(
            projectionA.ProviderBindings.Select(static binding => $"{binding.CapabilityId}|{binding.ProviderId}|{binding.PackId}"),
            projectionB.ProviderBindings.Select(static binding => $"{binding.CapabilityId}|{binding.ProviderId}|{binding.PackId}"),
            "Runtime inspector should sort provider bindings and resolve pack ids deterministically.");
        AssertEx.True(
            projectionA.ProviderBindings.All(static binding => string.Equals(binding.PackId, "house-rules", StringComparison.Ordinal)),
            "Runtime inspector should prefer the longest matching RulePack id when resolving provider provenance.");
        AssertEx.SequenceEqual(
            projectionA.CompatibilityDiagnostics.Select(static diagnostic => diagnostic.MessageParameters![0].Value.StringValue),
            ["missing-alpha", "missing-zeta"],
            "Runtime inspector should emit missing-pack diagnostics in deterministic pack order.");
        AssertEx.SequenceEqual(
            projectionA.MigrationPreview.Select(static item => item.SubjectId),
            ["house", "house-rules", "missing-alpha", "missing-zeta"],
            "Runtime inspector migration preview should follow deterministic RulePack ordering.");
    }

    private static void RuleProfileRegistryRuntimeLockCompileOrderAndProviderBindingsAreDeterministic()
    {
        RulePackRegistryEntry packBeta = CreateRulePackEntry(
            "zzz-pack",
            [
                new RulePackCapabilityDescriptor(
                    CapabilityId: RulePackCapabilityIds.ContentCatalog,
                    AssetKind: RulePackAssetKinds.Xml,
                    AssetMode: RulePackAssetModes.MergeCatalog)
            ],
            version: "1.1.0");
        RulePackRegistryEntry packAlpha = CreateRulePackEntry(
            "alpha-pack",
            [
                new RulePackCapabilityDescriptor(
                    CapabilityId: RulePackCapabilityIds.ContentCatalog,
                    AssetKind: RulePackAssetKinds.Xml,
                    AssetMode: RulePackAssetModes.MergeCatalog)
            ],
            dependencies: [new ArtifactVersionReference("zzz-pack", "1.1.0")],
            version: "2.0.0");

        DefaultRuleProfileRegistryService orderedA = CreateRuleProfileRegistryService([packAlpha, packBeta]);
        DefaultRuleProfileRegistryService orderedB = CreateRuleProfileRegistryService([packBeta, packAlpha]);

        RuleProfileRegistryEntry overlayA = orderedA
            .List(OwnerScope.LocalSingleUser, RulesetDefaults.Sr5)
            .First(entry => string.Equals(entry.Manifest.ProfileId, "local.sr5.current-overlays", StringComparison.Ordinal));
        RuleProfileRegistryEntry overlayB = orderedB
            .List(OwnerScope.LocalSingleUser, RulesetDefaults.Sr5)
            .First(entry => string.Equals(entry.Manifest.ProfileId, "local.sr5.current-overlays", StringComparison.Ordinal));
        ResolvedRuntimeLock lockA = overlayA.Manifest.RuntimeLock;
        ResolvedRuntimeLock lockB = overlayB.Manifest.RuntimeLock;

        AssertEx.SequenceEqual(
            lockA.RulePacks.Select(static candidate => $"{candidate.Id}@{candidate.Version}"),
            ["zzz-pack@1.1.0", "alpha-pack@2.0.0"],
            "Rule profile runtime lock should apply deterministic compile-order starting from explicit dependencies.");
        AssertEx.SequenceEqual(
            lockB.RulePacks.Select(static candidate => $"{candidate.Id}@{candidate.Version}"),
            ["zzz-pack@1.1.0", "alpha-pack@2.0.0"],
            "RulePack compile-order should be deterministic regardless of registry input order.");
        AssertEx.Equal(
            lockA.RuntimeFingerprint,
            lockB.RuntimeFingerprint,
            "RuntimeLock fingerprints should be deterministic for equivalent compile inputs.");
        AssertEx.Equal(
            "alpha-pack/content.catalog",
            lockA.ProviderBindings[RulePackCapabilityIds.ContentCatalog],
            "Dependency-ordered provider bindings should be deterministic.");
        AssertEx.Equal(
            lockA.ProviderBindings[RulePackCapabilityIds.ContentCatalog],
            lockB.ProviderBindings[RulePackCapabilityIds.ContentCatalog],
            "Provider binding maps should remain stable across input order changes.");
    }

    private static void RuleProfileRegistryRuntimeLockCompileOrderIsDeterministicForSharedTransitiveDependencies()
    {
        RulePackRegistryEntry sharedLeaf = CreateRulePackEntry(
            "shared-leaf",
            [
                new RulePackCapabilityDescriptor(
                    CapabilityId: RulePackCapabilityIds.ContentCatalog,
                    AssetKind: RulePackAssetKinds.Xml,
                    AssetMode: RulePackAssetModes.MergeCatalog)
            ]);
        RulePackRegistryEntry midA = CreateRulePackEntry(
            "middle-alpha",
            [
                new RulePackCapabilityDescriptor(
                    CapabilityId: RulePackCapabilityIds.ValidateCharacter,
                    AssetKind: RulePackAssetKinds.Xml,
                    AssetMode: RulePackAssetModes.MergeCatalog)
            ],
            dependencies: [new ArtifactVersionReference("shared-leaf", "1.0.0")]);
        RulePackRegistryEntry midB = CreateRulePackEntry(
            "middle-beta",
            [
                new RulePackCapabilityDescriptor(
                    CapabilityId: RulePackCapabilityIds.DeriveInitiative,
                    AssetKind: RulePackAssetKinds.Xml,
                    AssetMode: RulePackAssetModes.MergeCatalog)
            ],
            dependencies: [new ArtifactVersionReference("shared-leaf", "1.0.0")]);
        RulePackRegistryEntry topA = CreateRulePackEntry(
            "top-alpha",
            [
                new RulePackCapabilityDescriptor(
                    CapabilityId: RulePackCapabilityIds.BuildLabRecommendation,
                    AssetKind: RulePackAssetKinds.Xml,
                    AssetMode: RulePackAssetModes.MergeCatalog)
            ],
            dependencies:
            [
                new ArtifactVersionReference("middle-beta", "1.0.0"),
                new ArtifactVersionReference("shared-leaf", "1.0.0"),
                new ArtifactVersionReference("middle-alpha", "1.0.0")
            ]);
        RulePackRegistryEntry topB = CreateRulePackEntry(
            "top-beta",
            [
                new RulePackCapabilityDescriptor(
                    CapabilityId: RulePackCapabilityIds.SessionQuickActions,
                    AssetKind: RulePackAssetKinds.Xml,
                    AssetMode: RulePackAssetModes.MergeCatalog)
            ],
            dependencies:
            [
                new ArtifactVersionReference("middle-alpha", "1.0.0"),
                new ArtifactVersionReference("middle-beta", "1.0.0"),
                new ArtifactVersionReference("shared-leaf", "1.0.0")
            ]);

        DefaultRuleProfileRegistryService noisyA = CreateRuleProfileRegistryService(
        [
            topA,
            sharedLeaf,
            topB,
            midB,
            midA
        ]);
        DefaultRuleProfileRegistryService noisyB = CreateRuleProfileRegistryService(
        [
            topB,
            midA,
            sharedLeaf,
            midB,
            topA
        ]);

        RuleProfileRegistryEntry overlayA = noisyA
            .List(OwnerScope.LocalSingleUser, RulesetDefaults.Sr5)
            .First(entry => string.Equals(entry.Manifest.ProfileId, "local.sr5.current-overlays", StringComparison.Ordinal));
        RuleProfileRegistryEntry overlayB = noisyB
            .List(OwnerScope.LocalSingleUser, RulesetDefaults.Sr5)
            .First(entry => string.Equals(entry.Manifest.ProfileId, "local.sr5.current-overlays", StringComparison.Ordinal));
        ResolvedRuntimeLock lockA = overlayA.Manifest.RuntimeLock;
        ResolvedRuntimeLock lockB = overlayB.Manifest.RuntimeLock;

        AssertEx.SequenceEqual(
            lockA.RulePacks.Select(static candidate => $"{candidate.Id}@{candidate.Version}"),
            lockB.RulePacks.Select(static candidate => $"{candidate.Id}@{candidate.Version}"),
            "Shared transitive dependency compile-order should be stable regardless of root and dependency-order noise.");
        AssertEx.Equal(
            "shared-leaf/content.catalog",
            lockA.ProviderBindings[RulePackCapabilityIds.ContentCatalog],
            "Shared transitive dependency providers should resolve deterministically.");
        AssertEx.Equal(
            "shared-leaf/content.catalog",
            lockB.ProviderBindings[RulePackCapabilityIds.ContentCatalog],
            "Shared transitive dependency providers should resolve deterministically across input permutations.");
        AssertEx.Equal(lockA.RuntimeFingerprint, lockB.RuntimeFingerprint, "Runtime fingerprints should match across equivalent compile-order noise.");
    }

    private static void AiExplainProjectionEmitsStructuredProvenance()
    {
        DefaultAiExplainService service = new(
            new AiDigestServiceStub(),
            new RulesetPluginRegistry([new ExplainTestRulesetPlugin()]));

        AiExplainValueProjection? projection = service.GetExplainValue(
            OwnerScope.LocalSingleUser,
            new AiExplainValueQuery(
                RuntimeFingerprint: "sha256:test-runtime",
                CharacterId: "char-1",
                CapabilityId: RulePackCapabilityIds.DeriveStat,
                RulesetId: RulesetDefaults.Sr5));

        AssertEx.NotNull(projection, "Explain service should resolve the seeded explain projection.");
        AssertEx.NotNull(projection!.Provenance, "Explain projections should expose structured provenance.");
        AssertEx.Equal(
            "initiative.total",
            projection.ExplainEntryId,
            "Explain projections should default to the trace target key when the caller omits an explicit explain entry id.");
        AssertEx.Equal(
            AiExplainEntryKinds.DerivedValue,
            projection.Kind,
            "Derived explain projections should not be reclassified as quick actions merely because the descriptor is session-safe.");
        AssertEx.Equal(
            "combat-pack/derive.initiative",
            projection.ProviderId,
            "Explain projections should surface the resolved provider id.");
        AssertEx.Equal(
            "official.sr5.ops",
            projection.Provenance!.ProfileId,
            "Explain provenance should carry the active profile id when a session profile is available.");
        AssertEx.Equal(
            "combat-pack/derive.initiative",
            projection.Provenance.ProviderId,
            "Explain provenance should preserve the resolved provider id.");
        AssertEx.Equal(
            "combat-pack",
            projection.Provenance.PackId,
            "Explain provenance should resolve the bound RulePack id.");
        AssertEx.NotNull(
            projection.ProvenanceEnvelope,
            "Explain projections should emit structured provenance envelopes.");
        AssertEx.Equal(
            AiExplainEnvelopeSchemas.ProvenanceV1,
            projection.ProvenanceEnvelope!.Schema,
            "Explain provenance envelopes should publish the canonical schema marker.");
        AssertEx.NotNull(
            projection.EvidenceEnvelope,
            "Explain projections should emit structured evidence envelopes.");
        AssertEx.Equal(
            AiExplainEnvelopeSchemas.EvidenceV1,
            projection.EvidenceEnvelope!.Schema,
            "Explain evidence envelopes should publish the canonical schema marker.");
        AssertEx.True(
            projection.Evidence is { Count: >= 5 },
            "Explain projections should emit machine-readable evidence pointers.");
        IReadOnlyList<AiExplainEvidencePointerProjection> explainEvidence = projection.Evidence!;
        AiExplainEvidenceEnvelopeProjection evidenceEnvelope = projection.EvidenceEnvelope!;
        AssertEx.True(
            evidenceEnvelope.Pointers.Count == explainEvidence.Count,
            "Explain evidence envelopes should preserve the deterministic evidence pointer set.");
        AssertEx.True(
            explainEvidence.Any(pointer =>
                string.Equals(pointer.Kind, RulesetEvidencePointerKinds.RuleReference, StringComparison.Ordinal)
                && string.Equals(pointer.Pointer, "sr5.combat.initiative", StringComparison.Ordinal)),
            "Explain projections should surface rule-reference evidence from the underlying trace.");
        AssertEx.True(
            projection.Trace is { Count: >= 2 },
            "Explain projections should emit structured trace steps.");
        IReadOnlyList<AiExplainTraceStepProjection> trace = projection.Trace!;
        AssertEx.True(
            trace.Any(step =>
                string.Equals(step.Category, "derived-value", StringComparison.Ordinal)
                && string.Equals(step.RuleId, "sr5.combat.initiative", StringComparison.Ordinal)
                && step.Evidence is { Count: > 0 }),
            "Explain trace steps should preserve step-level provenance and evidence.");
        AssertEx.True(
            trace.Any(step =>
                string.Equals(step.Category, "diagnostic", StringComparison.Ordinal)
                && string.Equals(step.ExplanationKey, "ruleset.diagnostic.soft-cap", StringComparison.Ordinal)),
            "Explain projections should normalize diagnostics into keyed trace steps.");
    }

    private static void AiExplainProjectionPrefersTraceContextOverMismatchedSessionContext()
    {
        DefaultAiExplainService service = new(
            new AiDigestServiceMismatchedSessionStub(),
            new RulesetPluginRegistry([new ExplainTestRulesetPlugin()]));

        AiExplainValueProjection? projection = service.GetExplainValue(
            OwnerScope.LocalSingleUser,
            new AiExplainValueQuery(
                RuntimeFingerprint: "sha256:test-runtime",
                CharacterId: "char-1",
                CapabilityId: RulePackCapabilityIds.DeriveStat,
                RulesetId: RulesetDefaults.Sr5));

        AssertEx.NotNull(projection, "Explain service should still resolve a projection when the runtime summary is valid.");
        AssertEx.Equal(
            "initiative.total",
            projection!.ExplainEntryId,
            "Explain projections should still derive the explain entry id from the trace target.");
        AssertEx.Equal(
            "official.sr5.ops",
            projection.Provenance?.ProfileId,
            "Explain provenance should prefer the structured trace profile when the current session digest points at another runtime.");
        AssertEx.Equal(
            "combat-pack/derive.initiative",
            projection.ProviderId,
            "Explain projections should fall back to trace provider ids when the runtime binding map is incomplete.");
        AssertEx.Equal(
            "combat-pack",
            projection.PackId,
            "Explain projections should fall back to trace pack ids when provider bindings cannot resolve a pack.");
        AssertEx.NotNull(
            projection.ProvenanceEnvelope,
            "Explain projections should preserve provenance envelopes when runtime/session contexts diverge.");
        AssertEx.NotNull(
            projection.EvidenceEnvelope,
            "Explain projections should preserve evidence envelopes when runtime/session contexts diverge.");
        AssertEx.True(
            projection.Evidence is { Count: > 0 }
            && !projection.Evidence.Any(pointer =>
                string.Equals(pointer.Kind, RulesetEvidencePointerKinds.RuleProfile, StringComparison.Ordinal)
                && string.Equals(pointer.Pointer, "wrong-profile", StringComparison.Ordinal)),
            "Explain evidence should not leak session profile pointers from a mismatched runtime.");
    }

    private static void ContractGoldenJsonFixturesStayStable()
    {
        AssertGoldenJsonFixture("runtime-summary.golden.json", CreateRuntimeSummaryFixture());
        AssertGoldenJsonFixture("explain-trace.golden.json", CreateExplainTraceFixture());
        AssertGoldenJsonFixture("runtime-lock-diff.golden.json", CreateRuntimeLockDiffFixture());
        AssertGoldenJsonFixture("session-ledger.golden.json", CreateSessionLedgerFixture());
        AssertGoldenJsonFixture("sr4-parity-corpus.golden.json", CreateSr4ParityCorpusFixture());
        AssertGoldenJsonFixture("sr5-parity-corpus.golden.json", CreateSr5ParityCorpusFixture());
        AssertGoldenJsonFixture("sr6-parity-corpus.golden.json", CreateSr6ParityCorpusFixture());
    }

    private static void ContractNormalizationFixturesStayStable()
    {
        RuntimeLockInstallPreviewReceipt normalizedInstallPreviewA =
            RuntimeCompatibilityContractNormalizer.NormalizeRuntimeLockInstallPreview(CreateRuntimeLockInstallPreviewFixtureA());
        RuntimeLockInstallPreviewReceipt normalizedInstallPreviewB =
            RuntimeCompatibilityContractNormalizer.NormalizeRuntimeLockInstallPreview(CreateRuntimeLockInstallPreviewFixtureB());
        BuildKitManifest normalizedBuildKitManifestA =
            RuntimeCompatibilityContractNormalizer.NormalizeBuildKitManifest(CreateBuildKitManifestFixtureA());
        BuildKitManifest normalizedBuildKitManifestB =
            RuntimeCompatibilityContractNormalizer.NormalizeBuildKitManifest(CreateBuildKitManifestFixtureB());
        RuntimeLockInstallCandidate normalizedInstallCandidateA =
            RuntimeCompatibilityContractNormalizer.NormalizeRuntimeLockInstallCandidate(CreateRuntimeLockInstallCandidateFixtureA());
        RuntimeLockInstallCandidate normalizedInstallCandidateB =
            RuntimeCompatibilityContractNormalizer.NormalizeRuntimeLockInstallCandidate(CreateRuntimeLockInstallCandidateFixtureB());

        AssertEx.Equal(
            JsonSerializer.Serialize(normalizedInstallPreviewA, GoldenJsonOptions),
            JsonSerializer.Serialize(normalizedInstallPreviewB, GoldenJsonOptions),
            "Runtime-lock install previews should normalize order-insensitive inputs into a deterministic payload shape.");
        AssertEx.Equal(
            JsonSerializer.Serialize(normalizedBuildKitManifestA, GoldenJsonOptions),
            JsonSerializer.Serialize(normalizedBuildKitManifestB, GoldenJsonOptions),
            "BuildKit manifests should normalize order-insensitive inputs into a deterministic payload shape.");
        AssertEx.Equal(
            JsonSerializer.Serialize(normalizedInstallCandidateA, GoldenJsonOptions),
            JsonSerializer.Serialize(normalizedInstallCandidateB, GoldenJsonOptions),
            "Runtime compatibility candidates should normalize diagnostics into a deterministic payload shape.");

        AssertGoldenJsonFixture("runtime-lock-install-preview.normalized.golden.json", normalizedInstallPreviewA);
        AssertGoldenJsonFixture("buildkit-manifest.normalized.golden.json", normalizedBuildKitManifestA);
        AssertGoldenJsonFixture("runtime-lock-install-candidate.normalized.golden.json", normalizedInstallCandidateA);
    }

    private static void SessionAndRuntimeCompatibilityProjectionsStayDeterministic()
    {
        CharacterVersionReference baseCharacterVersion = new("char-1", "ver-1", RulesetDefaults.Sr5, "sha256:test");
        SessionEventEnvelope olderEvent = new(
            EventId: "evt-older",
            OverlayId: "overlay-1",
            BaseCharacterVersion: baseCharacterVersion,
            DeviceId: "device-1",
            ActorId: "actor-1",
            Sequence: 7,
            EventType: SessionOverlayEventKinds.PinChanged,
            Payload: new Dictionary<string, RulesetCapabilityValue>(StringComparer.Ordinal)
            {
                ["actionId"] = RulesetCapabilityBridge.FromObject("quick-heal"),
                ["isPinned"] = RulesetCapabilityBridge.FromObject(false)
            },
            CreatedAtUtc: DateTimeOffset.UnixEpoch.AddSeconds(1));
        SessionEventEnvelope newerEvent = new(
            EventId: "evt-newer",
            OverlayId: "overlay-1",
            BaseCharacterVersion: baseCharacterVersion,
            DeviceId: "device-1",
            ActorId: "actor-1",
            Sequence: 7,
            EventType: SessionOverlayEventKinds.PinChanged,
            Payload: new Dictionary<string, RulesetCapabilityValue>(StringComparer.Ordinal)
            {
                ["actionId"] = RulesetCapabilityBridge.FromObject("quick-heal"),
                ["isPinned"] = RulesetCapabilityBridge.FromObject(true)
            },
            CreatedAtUtc: DateTimeOffset.UnixEpoch.AddSeconds(2));

        DefaultSessionOverlayProjectionService sessionService = new();
        SessionOverlayProjection projectionA = sessionService.Replay(
            overlayId: "overlay-1",
            characterId: "char-1",
            runtimeFingerprint: "sha256:test",
            events: [newerEvent, olderEvent]);
        SessionOverlayProjection projectionB = sessionService.Replay(
            overlayId: "overlay-1",
            characterId: "char-1",
            runtimeFingerprint: "sha256:test",
            events: [olderEvent, newerEvent]);

        AssertEx.SequenceEqual(
            projectionA.AppliedEvents.Select(static candidate => candidate.EventId),
            projectionB.AppliedEvents.Select(static candidate => candidate.EventId),
            "Session replay should deterministically order same-sequence envelopes by timestamp and event id.");
        AssertEx.SequenceEqual(
            projectionA.PinnedActionIds,
            projectionB.PinnedActionIds,
            "Session replay should project stable compatibility state regardless of caller event ordering.");
        AssertEx.SequenceEqual(
            projectionA.PinnedActionIds,
            ["quick-heal"],
            "Session replay should resolve same-sequence pin changes consistently.");

        DefaultHubProjectCompatibilityService compatibilityService = new(
            new RulesetPluginRegistry([new Sr5RulesetPlugin()]),
            new RulePackRegistryServiceStub(
            [
                CreateRulePackEntry(
                    packId: "house-rules",
                    capabilities:
                    [
                        new RulePackCapabilityDescriptor(RulePackCapabilityIds.DeriveStat, RulePackAssetKinds.Lua, RulePackAssetModes.AddProvider)
                    ]),
                CreateRulePackEntry(
                    packId: "combat-pack",
                    capabilities:
                    [
                        new RulePackCapabilityDescriptor(RulePackCapabilityIds.SessionQuickActions, RulePackAssetKinds.Lua, RulePackAssetModes.AddProvider, SessionSafe: true)
                    ])
            ]),
            new RuleProfileRegistryServiceStub([CreateProfile()]),
            new BuildKitRegistryServiceStub(
            [
                CreateBuildKitRegistryEntry("buildkit-a", CreateBuildKitManifestFixtureA()),
                CreateBuildKitRegistryEntry("buildkit-b", CreateBuildKitManifestFixtureB())
            ]),
            new DefaultNpcVaultRegistryService(),
            new RuntimeInspectorServiceStub(null),
            new RuntimeLockRegistryServiceStub(
            [
                CreateRuntimeLockRegistryEntry(
                    lockId: "runtime-a",
                    runtimeLock: CreateCompatibilityRuntimeLockFixtureA()),
                CreateRuntimeLockRegistryEntry(
                    lockId: "runtime-b",
                    runtimeLock: CreateCompatibilityRuntimeLockFixtureB() with { RulesetId = RulesetDefaults.Sr5 })
            ]));

        HubProjectCompatibilityMatrix? runtimeMatrixA = compatibilityService.GetMatrix(
            OwnerScope.LocalSingleUser,
            HubCatalogItemKinds.RuntimeLock,
            "runtime-a",
            RulesetDefaults.Sr5);
        HubProjectCompatibilityMatrix? runtimeMatrixB = compatibilityService.GetMatrix(
            OwnerScope.LocalSingleUser,
            HubCatalogItemKinds.RuntimeLock,
            "runtime-b",
            RulesetDefaults.Sr5);
        AssertEx.NotNull(runtimeMatrixA, "Runtime compatibility matrix should resolve for runtime-a.");
        AssertEx.NotNull(runtimeMatrixB, "Runtime compatibility matrix should resolve for runtime-b.");

        AssertEx.SequenceEqual(
            runtimeMatrixA!.Rows.Select(FormatCompatibilityRow),
            runtimeMatrixB!.Rows.Select(FormatCompatibilityRow),
            "Runtime compatibility projections should remain deterministic across runtime lock ordering variance.");
        AssertEx.SequenceEqual(
            runtimeMatrixA.Capabilities?.Select(FormatCapabilityProjection) ?? [],
            runtimeMatrixB.Capabilities?.Select(FormatCapabilityProjection) ?? [],
            "Runtime compatibility capability projections should remain deterministic across runtime lock ordering variance.");

        HubProjectCompatibilityMatrix? buildKitMatrixA = compatibilityService.GetMatrix(
            OwnerScope.LocalSingleUser,
            HubCatalogItemKinds.BuildKit,
            "buildkit-a",
            RulesetDefaults.Sr5);
        HubProjectCompatibilityMatrix? buildKitMatrixB = compatibilityService.GetMatrix(
            OwnerScope.LocalSingleUser,
            HubCatalogItemKinds.BuildKit,
            "buildkit-b",
            RulesetDefaults.Sr5);
        AssertEx.NotNull(buildKitMatrixA, "BuildKit compatibility matrix should resolve for buildkit-a.");
        AssertEx.NotNull(buildKitMatrixB, "BuildKit compatibility matrix should resolve for buildkit-b.");

        AssertEx.SequenceEqual(
            buildKitMatrixA!.Rows.Select(FormatCompatibilityRow),
            buildKitMatrixB!.Rows.Select(FormatCompatibilityRow),
            "BuildKit compatibility projections should remain deterministic across runtime-requirement ordering variance.");
        AssertEx.True(
            buildKitMatrixA.Rows.Any(row => string.Equals(row.Kind, HubProjectCompatibilityRowKinds.CampaignReturn, StringComparison.Ordinal)),
            "BuildKit compatibility matrices should publish campaign return truth.");
        AssertEx.True(
            buildKitMatrixA.Rows.Any(row => string.Equals(row.Kind, HubProjectCompatibilityRowKinds.SupportClosure, StringComparison.Ordinal)),
            "BuildKit compatibility matrices should publish support closure truth.");
        AssertEx.True(
            buildKitMatrixA.Rows.Any(row =>
                string.Equals(row.Kind, HubProjectCompatibilityRowKinds.SessionRuntime, StringComparison.Ordinal)
                && row.Notes?.Contains("Next safe action:", StringComparison.Ordinal) == true),
            "BuildKit compatibility matrices should surface the next safe action in the session-runtime handoff notes.");

        HubProjectCompatibilityMatrix? npcEntryMatrix = compatibilityService.GetMatrix(
            OwnerScope.LocalSingleUser,
            HubCatalogItemKinds.NpcEntry,
            "red-samurai",
            RulesetDefaults.Sr5);
        HubProjectCompatibilityMatrix? npcPackMatrix = compatibilityService.GetMatrix(
            OwnerScope.LocalSingleUser,
            HubCatalogItemKinds.NpcPack,
            "renraku-security",
            RulesetDefaults.Sr5);
        HubProjectCompatibilityMatrix? encounterPackMatrix = compatibilityService.GetMatrix(
            OwnerScope.LocalSingleUser,
            HubCatalogItemKinds.EncounterPack,
            "renraku-checkpoint",
            RulesetDefaults.Sr5);
        AssertEx.NotNull(npcEntryMatrix, "NPC entry compatibility matrix should resolve for red-samurai.");
        AssertEx.NotNull(npcPackMatrix, "NPC pack compatibility matrix should resolve for renraku-security.");
        AssertEx.NotNull(encounterPackMatrix, "Encounter pack compatibility matrix should resolve for renraku-checkpoint.");
        AssertEx.True(
            npcEntryMatrix!.Rows.Any(row =>
                string.Equals(row.Kind, HubProjectCompatibilityRowKinds.RuntimeFingerprint, StringComparison.Ordinal)
                && string.Equals(row.CurrentValue, "sha256:core", StringComparison.Ordinal)),
            "NPC entry compatibility matrices should surface grounded runtime fingerprint posture when it exists.");
        AssertEx.True(
            npcEntryMatrix.Rows.Any(row =>
                string.Equals(row.Kind, HubProjectCompatibilityRowKinds.CampaignReturn, StringComparison.Ordinal)
                && string.Equals(row.State, HubProjectCompatibilityStates.Compatible, StringComparison.Ordinal)
                && row.Notes?.Contains("Red Samurai", StringComparison.Ordinal) == true),
            "NPC entry compatibility matrices should publish campaign-return guidance.");
        AssertEx.True(
            npcPackMatrix!.Rows.Any(row =>
                string.Equals(row.Kind, HubProjectCompatibilityRowKinds.SessionRuntime, StringComparison.Ordinal)
                && string.Equals(row.CurrentValue, "campaign-bindable", StringComparison.Ordinal)
                && row.Notes?.Contains("3 opposition seat(s)", StringComparison.Ordinal) == true),
            "NPC pack compatibility matrices should summarize prepared opposition seat counts.");
        AssertEx.True(
            encounterPackMatrix!.Rows.Any(row =>
                string.Equals(row.Kind, HubProjectCompatibilityRowKinds.SupportClosure, StringComparison.Ordinal)
                && string.Equals(row.State, HubProjectCompatibilityStates.Compatible, StringComparison.Ordinal)
                && row.Notes?.Contains("2 explicit role lane(s)", StringComparison.Ordinal) == true),
            "Encounter pack compatibility matrices should publish reusable GM prep support-closure guidance.");
    }

    private static void LocalizationFallbackHelpersNormalizeLegacyContracts()
    {
        RulesetExplainParameter[] parameters =
        [
            new("profileId", RulesetCapabilityBridge.FromObject("official.sr5.core"))
        ];

        RulesetCapabilityDiagnostic capabilityDiagnostic = new(
            Code: "experimental",
            Message: "ruleset.capability.experimental",
            MessageParameters: parameters);
        AssertEx.Equal(
            "ruleset.capability.experimental",
            RulesetCapabilityDiagnosticLocalization.ResolveMessageKey(capabilityDiagnostic),
            "Capability diagnostics should fall back to their message when a key is omitted.");
        AssertEx.Equal(
            1,
            RulesetCapabilityDiagnosticLocalization.ResolveMessageParameters(capabilityDiagnostic).Count,
            "Capability diagnostics should expose deterministic parameter collections.");

        RuntimeLockCompatibilityDiagnostic compatibilityDiagnostic = new(
            State: RuntimeLockCompatibilityStates.Compatible,
            Message: "runtime.lock.compatibility.compatible",
            RequiredRulesetId: RulesetDefaults.Sr5,
            RequiredRuntimeFingerprint: "sha256:runtime");
        AssertEx.Equal(
            "runtime.lock.compatibility.compatible",
            RuntimeLockContractLocalization.ResolveCompatibilityMessageKey(compatibilityDiagnostic),
            "Runtime lock compatibility diagnostics should fall back to their message when a key is omitted.");
        AssertEx.Equal(
            0,
            RuntimeLockContractLocalization.ResolveCompatibilityMessageParameters(compatibilityDiagnostic).Count,
            "Runtime lock compatibility diagnostics should normalize missing parameter lists to empty collections.");

        RuntimeInspectorWarning warning = new(
            Kind: RuntimeInspectorWarningKinds.Trust,
            Severity: RuntimeInspectorWarningSeverityLevels.Info,
            Message: "runtime.inspector.warning.trust.local-only");
        AssertEx.Equal(
            "runtime.inspector.warning.trust.local-only",
            RuntimeInspectorContractLocalization.ResolveMessageKey(warning),
            "Runtime inspector warnings should fall back to their message when a key is omitted.");
        AssertEx.Equal(
            0,
            RuntimeInspectorContractLocalization.ResolveMessageParameters(warning).Count,
            "Runtime inspector warnings should normalize missing parameter lists to empty collections.");

        RuntimeMigrationPreviewItem migrationPreview = new(
            Kind: RuntimeMigrationPreviewChangeKinds.RulePackAdded,
            Summary: "runtime.inspector.preview.rulepack-added");
        AssertEx.Equal(
            "runtime.inspector.preview.rulepack-added",
            RuntimeInspectorContractLocalization.ResolveSummaryKey(migrationPreview),
            "Runtime migration preview items should fall back to their summary when a key is omitted.");
        AssertEx.Equal(
            0,
            RuntimeInspectorContractLocalization.ResolveSummaryParameters(migrationPreview).Count,
            "Runtime migration preview items should normalize missing parameter lists to empty collections.");

        RulePackResolutionDiagnostic resolutionDiagnostic = new(
            Kind: RulePackResolutionDiagnosticKinds.MissingDependency,
            Severity: RulePackResolutionSeverityLevels.Warning,
            SubjectId: "house-rules",
            Message: "rulepack.compile.missing-dependency");
        AssertEx.Equal(
            "rulepack.compile.missing-dependency",
            RulePackResolutionDiagnosticLocalization.ResolveMessageKey(resolutionDiagnostic),
            "RulePack resolution diagnostics should fall back to their message when a key is omitted.");
        AssertEx.Equal(
            0,
            RulePackResolutionDiagnosticLocalization.ResolveMessageParameters(resolutionDiagnostic).Count,
            "RulePack resolution diagnostics should normalize missing parameter lists to empty collections.");

        BuildKitValidationIssue buildKitIssue = new(
            Kind: BuildKitValidationIssueKinds.MissingRulePack,
            Message: "buildkit.validation.missing-rulepack");
        AssertEx.Equal(
            "buildkit.validation.missing-rulepack",
            BuildKitContractLocalization.ResolveIssueMessageKey(buildKitIssue),
            "Build kit validation issues should fall back to their message when a key is omitted.");
        AssertEx.Equal(
            0,
            BuildKitContractLocalization.ResolveIssueMessageParameters(buildKitIssue).Count,
            "Build kit validation issues should normalize missing parameter lists to empty collections.");

        RuntimeLockInstallPreviewItem runtimeLockPreview = new(
            Kind: RuntimeLockInstallPreviewChangeKinds.RuntimeLockPinned,
            Summary: "runtime.lock.install.preview.runtime-lock-pinned",
            SubjectId: "sha256:runtime");
        AssertEx.Equal(
            "runtime.lock.install.preview.runtime-lock-pinned",
            RuntimeLockContractLocalization.ResolveInstallPreviewSummaryKey(runtimeLockPreview),
            "Runtime lock install previews should fall back to their summary when a key is omitted.");
        AssertEx.Equal(
            0,
            RuntimeLockContractLocalization.ResolveInstallPreviewSummaryParameters(runtimeLockPreview).Count,
            "Runtime lock install previews should normalize missing parameter lists to empty collections.");

        RulePackInstallPreviewItem rulePackPreview = new(
            Kind: RulePackInstallPreviewChangeKinds.InstallStateChanged,
            Summary: "rulepack.install.preview.install-state-changed",
            SubjectId: "house-rules");
        AssertEx.Equal(
            "rulepack.install.preview.install-state-changed",
            RulePackInstallContractLocalization.ResolvePreviewSummaryKey(rulePackPreview),
            "RulePack install previews should fall back to their summary when a key is omitted.");
        AssertEx.Equal(
            0,
            RulePackInstallContractLocalization.ResolvePreviewSummaryParameters(rulePackPreview).Count,
            "RulePack install previews should normalize missing parameter lists to empty collections.");

        RuleProfilePreviewItem ruleProfilePreview = new(
            Kind: RuleProfilePreviewChangeKinds.RuntimeLockPinned,
            Summary: "ruleprofile.preview.runtime-lock-pinned");
        AssertEx.Equal(
            "ruleprofile.preview.runtime-lock-pinned",
            RuleProfileContractLocalization.ResolvePreviewSummaryKey(ruleProfilePreview),
            "Rule profile previews should fall back to their summary when a key is omitted.");
        AssertEx.Equal(
            0,
            RuleProfileContractLocalization.ResolvePreviewSummaryParameters(ruleProfilePreview).Count,
            "Rule profile previews should normalize missing parameter lists to empty collections.");

        HubProjectCompatibilityRow compatibilityRow = new(
            Kind: HubProjectCompatibilityRowKinds.SessionRuntime,
            Label: "Session Runtime Bundle",
            State: HubProjectCompatibilityStates.Compatible,
            CurrentValue: "bundle-ready",
            RequiredValue: RulePackExecutionEnvironments.SessionRuntimeBundle,
            Notes: "2 RulePack(s) resolved");
        AssertEx.Equal(
            "Session Runtime Bundle",
            HubProjectCompatibilityContractLocalization.ResolveLabelKey(compatibilityRow),
            "Hub project compatibility rows should fall back to their label when a key is omitted.");
        AssertEx.Equal(
            "bundle-ready",
            HubProjectCompatibilityContractLocalization.ResolveCurrentValueKey(compatibilityRow),
            "Hub project compatibility rows should fall back to their current value when a key is omitted.");
        AssertEx.Equal(
            RulePackExecutionEnvironments.SessionRuntimeBundle,
            HubProjectCompatibilityContractLocalization.ResolveRequiredValueKey(compatibilityRow),
            "Hub project compatibility rows should fall back to their required value when a key is omitted.");
        AssertEx.Equal(
            "2 RulePack(s) resolved",
            HubProjectCompatibilityContractLocalization.ResolveNotesKey(compatibilityRow),
            "Hub project compatibility rows should fall back to their notes when a key is omitted.");
        AssertEx.Equal(
            0,
            HubProjectCompatibilityContractLocalization.ResolveNotesParameters(compatibilityRow).Count,
            "Hub project compatibility rows should normalize missing parameter lists to empty collections.");
    }

    private static void JournalProjectionIsDeterministicAndValidated()
    {
        DefaultJournalProjectionService service = new();
        JournalProjection projection = service.BuildProjection(
            scopeKind: JournalScopeKinds.Session,
            scopeId: "session-7",
            notes:
            [
                new NoteDocument(
                    NoteId: "note-2",
                    Owner: OwnerScope.LocalSingleUser,
                    ScopeKind: JournalScopeKinds.Session,
                    ScopeId: "session-7",
                    Title: "Aftermath",
                    Blocks:
                    [
                        new NoteBlock("block-b", NoteBlockKinds.Paragraph, "Second", DateTimeOffset.UnixEpoch.AddHours(2)),
                        new NoteBlock("block-a", NoteBlockKinds.Paragraph, "First", DateTimeOffset.UnixEpoch.AddHours(1))
                    ],
                    UpdatedAtUtc: DateTimeOffset.UnixEpoch.AddHours(4)),
                new NoteDocument(
                    NoteId: "note-1",
                    Owner: OwnerScope.LocalSingleUser,
                    ScopeKind: JournalScopeKinds.Session,
                    ScopeId: "session-7",
                    Title: "Prep",
                    Blocks:
                    [
                        new NoteBlock("block-c", NoteBlockKinds.Paragraph, "Only", DateTimeOffset.UnixEpoch.AddHours(3))
                    ],
                    UpdatedAtUtc: DateTimeOffset.UnixEpoch.AddHours(2))
            ],
            ledgerEntries:
            [
                new LedgerEntry(
                    EntryId: "ledger-2",
                    Owner: OwnerScope.LocalSingleUser,
                    ScopeKind: JournalScopeKinds.Session,
                    ScopeId: "session-7",
                    Kind: LedgerEntryKinds.Expense,
                    Amount: -200m,
                    Currency: "nuyen",
                    Label: "Bribes",
                    OccurredAtUtc: DateTimeOffset.UnixEpoch.AddHours(4),
                    NoteId: "missing-note"),
                new LedgerEntry(
                    EntryId: "ledger-1",
                    Owner: OwnerScope.LocalSingleUser,
                    ScopeKind: JournalScopeKinds.Session,
                    ScopeId: "session-7",
                    Kind: LedgerEntryKinds.Karma,
                    Amount: 2m,
                    Currency: "karma",
                    Label: "Run reward",
                    OccurredAtUtc: DateTimeOffset.UnixEpoch.AddHours(1),
                    NoteId: "note-1")
            ],
            timelineEvents:
            [
                new TimelineEvent(
                    EventId: "timeline-2",
                    Owner: OwnerScope.LocalSingleUser,
                    ScopeKind: JournalScopeKinds.Session,
                    ScopeId: "session-7",
                    Kind: TimelineEventKinds.Note,
                    Title: "Cleanup",
                    StartsAtUtc: DateTimeOffset.UnixEpoch.AddHours(6),
                    EndsAtUtc: DateTimeOffset.UnixEpoch.AddHours(5),
                    NoteId: "note-2",
                    LedgerEntryId: "missing-ledger"),
                new TimelineEvent(
                    EventId: "timeline-1",
                    Owner: OwnerScope.LocalSingleUser,
                    ScopeKind: JournalScopeKinds.Session,
                    ScopeId: "session-7",
                    Kind: TimelineEventKinds.Session,
                    Title: "Meet",
                    StartsAtUtc: DateTimeOffset.UnixEpoch.AddHours(2),
                    EndsAtUtc: DateTimeOffset.UnixEpoch.AddHours(3),
                    NoteId: "note-1",
                    LedgerEntryId: "ledger-1")
            ]);

        IReadOnlyList<RulesetCapabilityDiagnostic> diagnostics = service.Validate(projection);

        AssertEx.SequenceEqual(
            projection.Notes.Select(static note => note.NoteId),
            ["note-1", "note-2"],
            "Journal projections should order notes deterministically.");
        AssertEx.SequenceEqual(
            projection.Notes[1].Blocks.Select(static block => block.BlockId),
            ["block-a", "block-b"],
            "Journal projections should order note blocks deterministically.");
        AssertEx.SequenceEqual(
            projection.LedgerEntries.Select(static entry => entry.EntryId),
            ["ledger-1", "ledger-2"],
            "Journal projections should order ledger entries deterministically.");
        AssertEx.SequenceEqual(
            projection.TimelineEvents.Select(static entry => entry.EventId),
            ["timeline-1", "timeline-2"],
            "Journal projections should order timeline events deterministically.");
        AssertEx.SequenceEqual(
            diagnostics.Select(static diagnostic => diagnostic.Code),
            ["journal.ledger.note-missing", "journal.timeline.invalid-range", "journal.timeline.ledger-missing"],
            "Journal validation should emit deterministic keyed diagnostics.");
        AssertEx.True(
            diagnostics.All(static diagnostic => string.Equals(diagnostic.MessageKey, diagnostic.Code, StringComparison.Ordinal)),
            "Journal validation should keep diagnostics localization-ready.");
    }

    private static void BuildLabOutputsAreDeterministicAndLocalized()
    {
        DefaultBuildLabService service = new();

        IReadOnlyList<BuildVariantProjection> variantsA = service.GenerateBuildVariants(
            "Alice Runner",
            ["street-samurai", "face", "face"]);
        IReadOnlyList<BuildVariantProjection> variantsB = service.GenerateBuildVariants(
            "Alice Runner",
            ["face", "street-samurai"]);
        IReadOnlyList<BuildVariantProjection> fallbackVariants = service.GenerateBuildVariants("Alice Runner", []);
        KarmaSpendProjection progression = service.ProjectKarmaSpend("Alice Runner", string.Empty, []);
        IReadOnlyList<KarmaSpendProjection> progressionPaths = service.PlanProgressionPaths(
            "Alice Runner",
            ["street-samurai", "face"],
            [20, 40],
            ["face", "matrix-specialist"]);
        IReadOnlyList<BuildTrapChoice> traps = service.DetectTrapChoices("Alice Runner", "alice-runner-face-1");
        IReadOnlyList<BuildRoleOverlap> overlaps = service.DetectRoleOverlap(
            "Alice Runner",
            ["alice-runner-face-2", "alice-runner-generalist-1", "alice-runner-face-1"]);
        BuildTeamCoverageProjection teamCoverage = service.EvaluateTeamCoverage(
            "Alice Runner",
            ["alice-runner-face-2", "alice-runner-generalist-1", "alice-runner-face-1"],
            ["face", "matrix-specialist", "street-samurai"]);
        IReadOnlyList<BuildCorePackageSuggestion> packages = service.SuggestCorePackages("Alice Runner", "alice-runner-face-1");
        BuildVariantProjection? scoredVariant = service.ScoreBuildVariant("Alice Runner", "alice-runner-face-1");

        AssertEx.SequenceEqual(
            variantsA.Select(static variant => variant.VariantId),
            variantsB.Select(static variant => variant.VariantId),
            "Build Lab variants should remain deterministic across tag ordering and duplicate inputs.");
        AssertEx.True(
            variantsA.All(static variant =>
                string.Equals(variant.LabelKey, "buildlab.variant.label", StringComparison.Ordinal)
                && string.Equals(variant.SummaryKey, "buildlab.variant.summary", StringComparison.Ordinal)
                && variant.LabelParameters.Count > 0
                && variant.SummaryParameters.Count > 0
                && !string.IsNullOrWhiteSpace(variant.ExplainEntryId)),
            "Build Lab variants should expose localization-ready keys, parameters, and explain entry ids.");
        AssertEx.Equal(
            "buildlab.variant.constraint.secondary-role",
            variantsA[1].Constraints[0].ConstraintKey,
            "Secondary Build Lab variants should emit keyed constraints.");
        AssertEx.Equal(
            "buildlab.variant.role-tag-defaulted",
            fallbackVariants[0].Diagnostics![0].MessageKey,
            "Build Lab should emit keyed diagnostics when role tags fall back to the generalist variant.");

        AssertEx.SequenceEqual(
            progression.Steps.Select(static step => step.KarmaTotal),
            [25, 50, 100],
            "Build Lab progression should default milestones deterministically.");
        AssertEx.Equal(
            "buildlab.progression.milestone-defaulted",
            progression.Diagnostics![0].MessageKey,
            "Build Lab progression should emit keyed diagnostics when milestones default.");
        AssertEx.True(
            progression.Steps.All(static step =>
                string.Equals(step.SummaryKey, "buildlab.progression.step.summary", StringComparison.Ordinal)
                && step.SummaryParameters.Count > 0
                && !string.IsNullOrWhiteSpace(step.ExplainEntryId)),
            "Build Lab progression steps should expose localization-ready summaries.");
        AssertEx.SequenceEqual(
            progressionPaths.Select(static path => path.VariantId),
            ["alice-runner-face-1", "alice-runner-street-samurai-2"],
            "Build Lab progression planner should produce deterministic variant paths.");
        AssertEx.True(
            progressionPaths.All(static path => path.SummaryParameters.Any(parameter => string.Equals(parameter.Name, "constraintCount", StringComparison.Ordinal))),
            "Build Lab progression planner should surface campaign-constraint context on each path.");
        AssertEx.SequenceEqual(
            progressionPaths[0].MatchedConstraintTags ?? Array.Empty<string>(),
            ["face"],
            "Build Lab progression planner should surface deterministic matched campaign constraints for each path.");
        AssertEx.SequenceEqual(
            progressionPaths[0].MissingConstraintTags ?? Array.Empty<string>(),
            ["matrix-specialist"],
            "Build Lab progression planner should surface deterministic missing campaign constraints for each path.");
        AssertEx.Equal(
            50m,
            progressionPaths[0].ConstraintCoverageScore ?? -1m,
            "Build Lab progression planner should expose deterministic constraint coverage scoring.");
        AssertEx.Equal(
            "buildlab.progression.tradeoff.constraint-gap",
            progressionPaths[0].TradeoffSummaryKey,
            "Build Lab progression planner should emit a keyed tradeoff summary when campaign coverage is incomplete.");
        IReadOnlyList<RulesetExplainParameter> tradeoffSummaryParameters = progressionPaths[0].TradeoffSummaryParameters ?? Array.Empty<RulesetExplainParameter>();
        AssertEx.True(
            tradeoffSummaryParameters.Count > 0
            && tradeoffSummaryParameters.Any(parameter => string.Equals(parameter.Name, "initialConsistency", StringComparison.Ordinal))
            && tradeoffSummaryParameters.Any(parameter => string.Equals(parameter.Name, "finalCeiling", StringComparison.Ordinal)),
            "Build Lab progression planner should expose structured tradeoff parameters for early consistency and late ceiling.");
        AssertEx.Equal(
            "buildlab.progression.campaign-constraint-gap",
            progressionPaths[0].Diagnostics!.Last().MessageKey,
            "Build Lab progression planner should emit keyed diagnostics when campaign constraints are missing.");

        AssertEx.Equal(
            "buildlab.trap.resource-overcommit",
            traps[0].ReasonKey,
            "Build Lab trap choices should emit keyed reasons.");
        AssertEx.True(
            traps[0].Parameters.Count >= 4 && !string.IsNullOrWhiteSpace(traps[0].ExplainEntryId),
            "Build Lab trap choices should expose structured parameters and explain entry ids.");

        AssertEx.SequenceEqual(
            overlaps.Select(static overlap => $"{overlap.LeftVariantId}|{overlap.RightVariantId}|{overlap.OverlapScore}"),
            [
                "alice-runner-face-1|alice-runner-face-2|1.0",
                "alice-runner-face-1|alice-runner-generalist-1|0.6",
                "alice-runner-face-2|alice-runner-generalist-1|0.6"
            ],
            "Build Lab role-overlap projections should remain deterministically ranked.");
        AssertEx.True(
            overlaps.All(static overlap =>
                string.Equals(overlap.ReasonKey, "buildlab.role-overlap.summary", StringComparison.Ordinal)
                && overlap.ReasonParameters.Count == 4
                && !string.IsNullOrWhiteSpace(overlap.ExplainEntryId)),
            "Build Lab role-overlap projections should expose keyed reasons and explain hooks.");
        AssertEx.Equal(
            "buildlab.team.summary",
            teamCoverage.SummaryKey,
            "Build Lab team coverage should expose a keyed summary surface.");
        AssertEx.SequenceEqual(
            teamCoverage.MissingRoleTags,
            ["matrix-specialist", "street-samurai"],
            "Build Lab team coverage should surface deterministic missing-role output.");
        AssertEx.SequenceEqual(
            teamCoverage.CoveredRoleTags ?? Array.Empty<string>(),
            ["face"],
            "Build Lab team coverage should surface deterministic covered-role output.");
        AssertEx.SequenceEqual(
            teamCoverage.DuplicateRoleTags ?? Array.Empty<string>(),
            ["face"],
            "Build Lab team coverage should surface deterministic duplicate-role output.");
        AssertEx.True(
            teamCoverage.RoleOverlaps.Count == overlaps.Count && teamCoverage.CoverageScore == 33.33m,
            "Build Lab team coverage should reuse role-overlap evidence and deterministic coverage scoring.");
        AssertEx.SequenceEqual(
            teamCoverage.Diagnostics!.Select(static diagnostic => diagnostic.MessageKey),
            ["buildlab.team.missing-role-tags", "buildlab.team.duplicate-role-tags", "buildlab.team.role-pressure-high"],
            "Build Lab team coverage should emit deterministic missing-role, duplicate-role, and pressure diagnostics.");
        AssertEx.True(
            teamCoverage.SummaryParameters.Any(static parameter => string.Equals(parameter.Name, "coveredRoleCount", StringComparison.Ordinal))
            && teamCoverage.SummaryParameters.Any(static parameter => string.Equals(parameter.Name, "duplicateRoleCount", StringComparison.Ordinal)),
            "Build Lab team coverage should expose covered-role and duplicate-role counts in the summary parameters.");
        AssertEx.True(
            teamCoverage.RolePressureScore > 0m && !string.IsNullOrWhiteSpace(teamCoverage.ExplainEntryId),
            "Build Lab team coverage should surface deterministic role pressure and explain hooks.");

        AssertEx.SequenceEqual(
            packages.Select(static package => package.PackageId),
            ["face.core.a", "face.core.b"],
            "Build Lab package suggestions should remain deterministically ranked.");
        AssertEx.True(
            packages.All(static package =>
                string.Equals(package.LabelKey, "buildlab.package.label", StringComparison.Ordinal)
                && string.Equals(package.SummaryKey, "buildlab.package.summary", StringComparison.Ordinal)
                && package.LabelParameters.Count > 0
                && package.SummaryParameters.Count > 0
                && !string.IsNullOrWhiteSpace(package.ExplainEntryId)),
            "Build Lab package suggestions should expose localization-ready labels, summaries, and explain hooks.");

        AssertEx.NotNull(scoredVariant, "Build Lab should resolve exact variant ids when scoring a generated variant.");
    }

    private static void BuildRouteProviderScaffoldUsesDeterministicBuildLabOutputs()
    {
        NotImplementedAiProvider provider = new(AiProviderIds.AiMagicx);
        AiProviderRouteDecision routeDecision = new(
            RouteType: AiRouteTypes.Build,
            ProviderId: AiProviderIds.AiMagicx,
            Reason: "typed build stub provider",
            BudgetUnit: AiBudgetUnits.ChummerAiUnits,
            ToolingEnabled: true);
        AiGroundingBundle grounding = new(
            RouteType: AiRouteTypes.Build,
            RuntimeFingerprint: "sha256:build-provider",
            CharacterId: "char-build-provider",
            ConversationId: "conv-build-provider",
            RuntimeFacts: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["runtimeFingerprint"] = "sha256:build-provider"
            },
            CharacterFacts: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["characterId"] = "char-build-provider",
                ["displayName"] = "Switch",
                ["buildMethod"] = "Priority",
                ["workspaceId"] = "ws-build-provider"
            },
            Constraints: ["No mutation."],
            RetrievedItems:
            [
                new AiRetrievedItem(
                    CorpusId: AiRetrievalCorpusIds.Community,
                    ItemId: "build-idea-1",
                    Title: "Crew Fit Note",
                    Summary: "Face support remains thin when the lane stays combat-first.")
            ],
            AllowedTools:
            [
                AiGatewayDefaults.ResolveToolDescriptor(AiToolIds.SimulateKarmaSpend),
                AiGatewayDefaults.ResolveToolDescriptor(AiToolIds.SearchBuildIdeas),
                AiGatewayDefaults.ResolveToolDescriptor(AiToolIds.CreateApplyPreview)
            ]);
        AiBudgetSnapshot budget = new(
            BudgetUnit: AiBudgetUnits.ChummerAiUnits,
            MonthlyAllowance: 120,
            MonthlyConsumed: 0,
            BurstLimitPerMinute: 6);
        AiProviderTurnPlan plan = new(
            ProviderId: AiProviderIds.AiMagicx,
            RouteType: AiRouteTypes.Build,
            ConversationId: "conv-build-provider",
            UserMessage: "Build a street samurai for this crew and call out missing roles.",
            SystemPrompt: "Structured Chummer data first.",
            Stream: true,
            AttachmentIds: [],
            RetrievalCorpusIds: [AiRetrievalCorpusIds.Runtime, AiRetrievalCorpusIds.Community],
            AllowedTools:
            [
                AiGatewayDefaults.ResolveToolDescriptor(AiToolIds.SimulateKarmaSpend),
                AiGatewayDefaults.ResolveToolDescriptor(AiToolIds.SearchBuildIdeas),
                AiGatewayDefaults.ResolveToolDescriptor(AiToolIds.CreateApplyPreview)
            ],
            GroundingSections:
            [
                new AiGroundingSection(AiGroundingSectionIds.Runtime, "Runtime", ["runtimeFingerprint: sha256:build-provider"]),
                new AiGroundingSection(AiGroundingSectionIds.Character, "Character", ["displayName: Switch", "buildMethod: Priority"]),
                new AiGroundingSection(AiGroundingSectionIds.AllowedTools, "Allowed Tools", [AiToolIds.SimulateKarmaSpend, AiToolIds.SearchBuildIdeas, AiToolIds.CreateApplyPreview], Structured: false)
            ],
            RouteDecision: routeDecision,
            Grounding: grounding,
            Budget: budget);

        AiConversationTurnResponse response = provider.CompleteTurn(OwnerScope.LocalSingleUser, plan);

        AssertEx.Equal(AiRouteTypes.Build, response.RouteType, "Build route provider scaffold should preserve the build route type.");
        AssertEx.Equal(AiProviderIds.AiMagicx, response.ProviderId, "Build route provider scaffold should preserve the provider id.");
        AssertEx.Equal("Line's clean. I'm grounding this against your current Chummer runtime.", response.FlavorLine, "Build route provider scaffold should keep the grounded build flavor line.");
        AssertEx.NotNull(response.StructuredAnswer, "Build route provider scaffold should emit a structured answer.");
        AiStructuredAnswer structuredAnswer = response.StructuredAnswer!;
        AssertEx.Equal(AiConfidenceLevels.Grounded, structuredAnswer.Confidence, "Build route provider scaffold should upgrade to grounded confidence when deterministic Build Lab output is available.");
        AssertEx.True(structuredAnswer.Summary.Contains("Deterministic Build Lab planner ranked", StringComparison.Ordinal), "Build route provider scaffold should summarize deterministic planner output.");
        AssertEx.True(structuredAnswer.Recommendations.Count > 0, "Build route provider scaffold should emit deterministic planner recommendations.");
        AssertEx.True(structuredAnswer.Evidence.Any(static entry => string.Equals(entry.Title, "Crew-fit coverage", StringComparison.Ordinal)), "Build route provider scaffold should surface crew-fit evidence.");
        AssertEx.True(structuredAnswer.Evidence.Any(static entry => string.Equals(entry.Title, "Rule-environment diff", StringComparison.Ordinal)), "Build route provider scaffold should surface rule-environment diff evidence.");
        AssertEx.True(structuredAnswer.Risks.Any(static risk => string.Equals(risk.Title, "Missing campaign role coverage", StringComparison.Ordinal)), "Build route provider scaffold should surface missing-role pressure as an explicit risk.");
        AssertEx.True(structuredAnswer.ActionDrafts.Any(static draft => string.Equals(draft.ActionId, AiSuggestedActionIds.PreviewKarmaSpend, StringComparison.Ordinal)), "Build route provider scaffold should queue a karma preview action draft.");
        AssertEx.True(structuredAnswer.ActionDrafts.Any(static draft => string.Equals(draft.ActionId, AiSuggestedActionIds.PreviewApplyPlan, StringComparison.Ordinal)), "Build route provider scaffold should queue an apply-preview draft.");
        AssertEx.True(structuredAnswer.ActionDrafts.Any(static draft => string.Equals(draft.ActionId, AiSuggestedActionIds.BrowseBuildIdeas, StringComparison.Ordinal)), "Build route provider scaffold should queue a build-ideas draft.");
        AssertEx.True(response.SuggestedActions.Any(static action => string.Equals(action.ActionId, AiSuggestedActionIds.BrowseBuildIdeas, StringComparison.Ordinal)), "Build route provider scaffold should expose the build-ideas follow-up action.");
        AssertEx.True(response.ToolInvocations.Any(static invocation => string.Equals(invocation.ToolId, AiToolIds.SearchBuildIdeas, StringComparison.Ordinal)), "Build route provider scaffold should expose the build-ideas tool seam.");
        AssertEx.True(response.ToolInvocations.Any(static invocation => string.Equals(invocation.ToolId, AiToolIds.CreateApplyPreview, StringComparison.Ordinal)), "Build route provider scaffold should expose the apply-preview tool seam.");
    }

    private static void BuildRouteGatewayUsesDeterministicBuildLabOutputs()
    {
        NotImplementedAiGatewayService service = new();

        AiApiResult<AiConversationTurnResponse> result = service.SendBuildTurn(
            OwnerScope.LocalSingleUser,
            new AiConversationTurnRequest(
                Message: "Build a matrix face for this crew and keep role pressure visible.",
                ConversationId: "conv-build-1",
                RuntimeFingerprint: "sha256:build-runtime",
                CharacterId: "char-build-1",
                WorkspaceId: "ws-build-1"));

        AssertEx.True(result.IsImplemented, "Build route gateway should stay implemented through the deterministic scaffold.");
        AssertEx.NotNull(result.Payload, "Build route gateway should return a payload.");
        AiConversationTurnResponse response = result.Payload!;
        AssertEx.Equal("conv-build-1", response.ConversationId, "Build route gateway should preserve the conversation id.");
        AssertEx.Equal(AiRouteTypes.Build, response.RouteType, "Build route gateway should preserve the build route type.");
        AssertEx.Equal(AiProviderIds.AiMagicx, response.ProviderId, "Build route gateway should use the build route primary provider.");
        AssertEx.Equal("Line's clean. I'm grounding this against your current Chummer runtime.", response.FlavorLine, "Build route gateway should keep the grounded build flavor line.");
        AssertEx.NotNull(response.StructuredAnswer, "Build route gateway should emit a structured answer.");
        AiStructuredAnswer structuredAnswer = response.StructuredAnswer!;
        AssertEx.Equal(AiConfidenceLevels.Grounded, structuredAnswer.Confidence, "Build route gateway should upgrade to grounded confidence when deterministic Build Lab output is available.");
        AssertEx.True(structuredAnswer.Summary.Contains("Deterministic Build Lab planner ranked", StringComparison.Ordinal), "Build route gateway should summarize deterministic planner output.");
        AssertEx.True(structuredAnswer.Evidence.Any(static entry => string.Equals(entry.Title, "Crew-fit coverage", StringComparison.Ordinal)), "Build route gateway should surface crew-fit evidence.");
        AssertEx.True(structuredAnswer.Evidence.Any(static entry => string.Equals(entry.Title, "Rule-environment diff", StringComparison.Ordinal)), "Build route gateway should surface rule-environment diff evidence.");
        AssertEx.True(structuredAnswer.ActionDrafts.Any(static draft => string.Equals(draft.ActionId, AiSuggestedActionIds.PreviewKarmaSpend, StringComparison.Ordinal)), "Build route gateway should queue a karma preview action draft.");
        AssertEx.True(structuredAnswer.ActionDrafts.Any(static draft => string.Equals(draft.ActionId, AiSuggestedActionIds.PreviewApplyPlan, StringComparison.Ordinal)), "Build route gateway should queue an apply-preview draft.");
        AssertEx.True(structuredAnswer.ActionDrafts.Any(static draft => string.Equals(draft.ActionId, AiSuggestedActionIds.BrowseBuildIdeas, StringComparison.Ordinal)), "Build route gateway should queue a build-ideas draft.");
        AssertEx.True(response.SuggestedActions.Any(static action => string.Equals(action.ActionId, AiSuggestedActionIds.PreviewKarmaSpend, StringComparison.Ordinal)), "Build route gateway should expose the karma preview action.");
        AssertEx.True(response.SuggestedActions.Any(static action => string.Equals(action.ActionId, AiSuggestedActionIds.PreviewApplyPlan, StringComparison.Ordinal)), "Build route gateway should expose the apply-preview action.");
        AssertEx.True(response.SuggestedActions.Any(static action => string.Equals(action.ActionId, AiSuggestedActionIds.BrowseBuildIdeas, StringComparison.Ordinal)), "Build route gateway should expose the build-ideas action.");
        AssertEx.True(response.ToolInvocations.Any(static invocation => string.Equals(invocation.ToolId, AiToolIds.SimulateKarmaSpend, StringComparison.Ordinal)), "Build route gateway should expose the karma simulation tool seam.");
        AssertEx.True(response.ToolInvocations.Any(static invocation => string.Equals(invocation.ToolId, AiToolIds.SearchBuildIdeas, StringComparison.Ordinal)), "Build route gateway should expose the build-ideas tool seam.");
        AssertEx.True(response.ToolInvocations.Any(static invocation => string.Equals(invocation.ToolId, AiToolIds.CreateApplyPreview, StringComparison.Ordinal)), "Build route gateway should expose the apply-preview tool seam.");
        AssertEx.NotNull(response.Grounding.Coverage, "Build route gateway should preserve grounding coverage.");
        AssertEx.Equal(100, response.Grounding.Coverage!.ScorePercent, "Build route gateway should keep full grounding coverage in the deterministic scaffold.");
    }

    private static void BuildLabWorkspaceProjectionFactoryProjectsIntakeState()
    {
        BuildLabConceptIntakeProjection projection = BuildLabWorkspaceProjectionFactory.Create(
            profile: new CharacterProfileSection(
                Name: "Neo",
                Alias: "The One",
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
                Concept: "Street Samurai",
                Description: "Combat specialist",
                Background: "Seattle runner",
                CreatedVersion: "1.0",
                AppVersion: "1.0",
                BuildMethod: "Priority",
                GameplayOption: "Standard",
                Created: true,
                Adept: false,
                Magician: false,
                Technomancer: false,
                AI: false,
                MainMugshotIndex: -1,
                MugshotCount: 0),
            progress: new CharacterProgressSection(15m, 2500m, 0m, 0, 0, 0, 0, 0, 0, 0, 0, 0, 6m, 0, 0, false, false, false),
            rules: new CharacterRulesSection("SR5", "default.xml", "Standard", 25, 10, 25, 3, []),
            build: new CharacterBuildSection("Priority", "A", "B", "C", "D", "E", string.Empty, 0, 0, 0, 0, 0, 0),
            skills: new CharacterSkillsSection(1, 0, [new CharacterSkillSummary("s1", "suid1", "Combat", false, 6, 0, [])]),
            awakening: new CharacterAwakeningSection(false, false, false, false, false, false, false, 0, 0, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, 0, 0, 0, 0, 0),
            rulesetId: RulesetDefaults.Sr5);

        AssertEx.Equal("pending-workspace", projection.WorkspaceId, "Build Lab projection factory should emit a placeholder workspace id before binding.");
        AssertEx.Equal("workflow.build-lab", projection.WorkflowId, "Build Lab projection factory should emit the canonical workflow id.");
        AssertEx.Equal("sr5", projection.RulesetId, "Build Lab projection factory should preserve the ruleset id.");
        AssertEx.Equal("Priority", projection.BuildMethod, "Build Lab projection factory should preserve the active build method.");
        AssertEx.True(projection.RoleBadges.Count > 0, "Build Lab projection factory should surface inferred role badges.");
        AssertEx.True(projection.Variants.Count > 0, "Build Lab projection factory should surface deterministic variant cards.");
        AssertEx.True(projection.ProgressionTimelines.Count > 0, "Build Lab projection factory should surface progression timelines.");
        AssertEx.NotNull(projection.TeamCoverage, "Build Lab projection factory should surface team coverage.");
        AssertEx.Equal(
            "Coverage score is 33.33% with Street Samurai already covered and Face | Matrix Specialist still missing.",
            projection.CampaignFitSummary,
            "Build Lab projection factory should surface explicit crew-fit coverage in the campaign-fit summary.");
        AssertEx.Equal(
            "Coverage score is 33.33% with Street Samurai already covered and Face | Matrix Specialist still missing.",
            projection.TeamCoverage!.CoverageSummary,
            "Build Lab projection factory should surface deterministic covered and missing role summaries.");
        AssertEx.Equal(
            "Role pressure is 60%; duplicate lanes stay visible as none.",
            projection.TeamCoverage.RolePressureSummary,
            "Build Lab projection factory should surface deterministic role-pressure wording.");
        AssertEx.Equal(
            "Street Samurai Progression reaches a governed 100 Karma handoff checkpoint with explicit receipts instead of a hidden plan.",
            projection.SupportClosureSummary,
            "Build Lab projection factory should surface the deterministic support-closure handoff checkpoint.");
        AssertEx.True(
            projection.Watchouts?.Any(static watchout => watchout.Contains("Crew still needs Face | Matrix Specialist", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should keep missing-role watchouts explicit.");
        AssertEx.True(
            projection.Watchouts?.Any(static watchout => watchout.Contains("100 Karma checkpoint still carries", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should keep late-checkpoint risk watchouts explicit.");
        AssertEx.True(
            projection.Actions?.Any(static action => string.Equals(action.ActionId, "next-variants", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose the governed handoff action.");
        AssertEx.True(
            projection.Actions?.Any(static action => string.Equals(action.ActionId, "save-template", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose deterministic template export handoff.");
        AssertEx.True(
            projection.Actions?.Any(static action => string.Equals(action.ActionId, "open-foundry-export", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose governed Foundry-class exchange handoff.");
        AssertEx.True(
            projection.Actions?.Any(static action => string.Equals(action.ActionId, "open-json-exchange", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose governed JSON exchange handoff.");
        AssertEx.True(
            projection.Actions?.Any(static action => string.Equals(action.ActionId, "open-sheet-viewer", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose explicit sheet-viewer handoff.");
        AssertEx.True(
            projection.Actions?.Any(static action => string.Equals(action.ActionId, "open-print-pdf-export", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose explicit print-PDF export handoff.");
        AssertEx.True(
            projection.Actions?.Any(static action => string.Equals(action.ActionId, "open-replay-timeline", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose explicit replay-timeline handoff.");
        AssertEx.True(
            projection.Actions?.Any(static action => string.Equals(action.ActionId, "open-session-recap", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose explicit session-recap handoff.");
        AssertEx.True(
            projection.Actions?.Any(static action => string.Equals(action.ActionId, "open-run-module", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose explicit run-module handoff.");
        AssertEx.True(
            projection.ExportTargets?.Any(static target => string.Equals(target.TargetId, "target.character-template", StringComparison.Ordinal)
                && string.Equals(target.TargetKind, BuildLabExportTargetKinds.CharacterTemplate, StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose character-template export target wiring.");
        AssertEx.True(
            projection.ExportTargets?.Any(static target => string.Equals(target.TargetId, "target.foundry-export", StringComparison.Ordinal)
                && string.Equals(target.TargetKind, BuildLabExportTargetKinds.Workflow, StringComparison.Ordinal)
                && string.Equals(target.WorkflowId, "workflow.exchange.foundry", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose Foundry-class exchange workflow wiring.");
        AssertEx.True(
            projection.ExportTargets?.Any(static target => string.Equals(target.TargetId, "target.json-exchange", StringComparison.Ordinal)
                && string.Equals(target.TargetKind, BuildLabExportTargetKinds.Workflow, StringComparison.Ordinal)
                && string.Equals(target.WorkflowId, "workflow.exchange.json", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose JSON exchange workflow wiring.");
        AssertEx.True(
            projection.ExportTargets?.Any(static target => string.Equals(target.TargetId, "target.sheet-viewer", StringComparison.Ordinal)
                && string.Equals(target.TargetKind, BuildLabExportTargetKinds.Workflow, StringComparison.Ordinal)
                && string.Equals(target.WorkflowId, "workflow.viewer.sheet", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose sheet-viewer workflow wiring.");
        AssertEx.True(
            projection.ExportTargets?.Any(static target => string.Equals(target.TargetId, "target.print-pdf-export", StringComparison.Ordinal)
                && string.Equals(target.TargetKind, BuildLabExportTargetKinds.Workflow, StringComparison.Ordinal)
                && string.Equals(target.WorkflowId, "workflow.export.pdf", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose print-PDF workflow wiring.");
        AssertEx.True(
            projection.ExportTargets?.Any(static target => string.Equals(target.TargetId, "target.replay-timeline", StringComparison.Ordinal)
                && string.Equals(target.TargetKind, BuildLabExportTargetKinds.Workflow, StringComparison.Ordinal)
                && string.Equals(target.WorkflowId, "workflow.replay.timeline", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose replay-timeline workflow wiring.");
        AssertEx.True(
            projection.ExportTargets?.Any(static target => string.Equals(target.TargetId, "target.session-recap", StringComparison.Ordinal)
                && string.Equals(target.TargetKind, BuildLabExportTargetKinds.Workflow, StringComparison.Ordinal)
                && string.Equals(target.WorkflowId, "workflow.recap.session", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose session-recap workflow wiring.");
        AssertEx.True(
            projection.ExportTargets?.Any(static target => string.Equals(target.TargetId, "target.run-module", StringComparison.Ordinal)
                && string.Equals(target.TargetKind, BuildLabExportTargetKinds.Workflow, StringComparison.Ordinal)
                && string.Equals(target.WorkflowId, "workflow.module.run", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should expose run-module workflow wiring.");
        AssertEx.True(
            projection.ExportPayloads?.SelectMany(static payload => payload.Fields)
                .Any(static field => string.Equals(field.FieldId, "rule-environment", StringComparison.Ordinal)
                    && field.Value.Contains("Grounded in", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should stamp rule-environment summary onto governed export payloads.");
        AssertEx.True(
            projection.ExportPayloads?.SelectMany(static payload => payload.Fields)
                .Any(static field => string.Equals(field.FieldId, "explain-receipt", StringComparison.Ordinal)
                    && field.Value.Contains("buildlab", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should stamp explain receipt ids onto governed export payloads.");
        AssertEx.True(
            projection.ExportPayloads?.SelectMany(static payload => payload.Fields)
                .Any(static field => string.Equals(field.FieldId, "rule-environment-diff", StringComparison.Ordinal)
                    && field.Value.Contains("->", StringComparison.Ordinal)
                    && field.Value.Contains("(clear)", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should stamp rule-environment before/after diff posture onto governed export payloads.");
        AssertEx.True(
            projection.ExportPayloads?.SelectMany(static payload => payload.Fields)
                .Any(static field => string.Equals(field.FieldId, "rule-environment-diff-summary", StringComparison.Ordinal)
                    && field.Value.Contains("diff is clear", StringComparison.Ordinal)) == true,
            "Build Lab projection factory should stamp rule-environment diff summary receipts onto governed export payloads.");
    }

    private static void WorkspaceServiceRebindsBuildLabWorkspaceIds()
    {
        RecordingBuildLabWorkspaceStore store = new();
        CharacterWorkspaceId id = store.Create(new WorkspaceDocument(
            PayloadEnvelope: new WorkspacePayloadEnvelope(
                RulesetId: RulesetDefaults.Sr5,
                SchemaVersion: 1,
                PayloadKind: "test/build-lab",
                Payload: "{}"),
            Format: WorkspaceDocumentFormat.Json));
        WorkspaceService service = new(
            store,
            new RulesetWorkspaceCodecResolver([new RecordingBuildLabWorkspaceCodec()]),
            new WorkspaceImportRulesetDetector());

        BuildLabConceptIntakeProjection? projection = service.GetSection(id, "build-lab") as BuildLabConceptIntakeProjection;

        AssertEx.NotNull(projection, "WorkspaceService should return the Build Lab projection.");
        AssertEx.Equal(id.Value, projection!.WorkspaceId, "WorkspaceService should rebind the Build Lab projection to the live workspace id.");
        AssertEx.Equal("workflow.build-lab", projection.WorkflowId, "WorkspaceService should preserve the workflow id while rebinding the workspace id.");
    }

    private static void LegacyChummer5FixtureCorpusImportsRoundTripThroughWorkspaceService()
    {
        string[] expectedFixtureNames =
        [
            "Apex Predator.chum5",
            "BLUE.chum5",
            "Barrett.chum5",
            "Bastion.chum5",
            "Blindfire.chum5",
            "Davis Jones.chum5",
            "Draught.chum5",
            "Fuzzy-chargen.chum5",
            "Gangerbean.chum5",
            "Gentle Earthquake.chum5",
            "Ghile Mear.chum5",
            "Glessner.chum5",
            "Harmony.chum5",
            "Miko.chum5",
            "Mittens Chargen.chum5",
            "Monomax (approved) 3.chum5",
            "Munin.chum5",
            "Munin_Career.chum5",
            "Ocelot2.0.chum5",
            "Pañcama.chum5",
            "Popstar.chum5",
            "Rez0luti0n2.0.chum5",
            "SCSi.chum5",
            "Serpent.chum5",
            "Skink.chum5",
            "Soma (Career).chum5",
            "Soma.chum5",
            "Spirit_Warden.chum5",
            "Tenshi.chum5",
            "Ushi Resub.chum5",
            "Wesson.chum5",
            "Yeti-#ffffff2.chum5",
            "prime.chum5",
            "resub.chum5"
        ];
        string[] actualFixtureNames = Directory.EnumerateFiles(GetLegacyFixtureDirectory(), "*.chum5", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(static fileName => !string.IsNullOrWhiteSpace(fileName))
            .Cast<string>()
            .OrderBy(static fileName => fileName, StringComparer.Ordinal)
            .ToArray();

        AssertEx.SequenceEqual(
            expectedFixtureNames,
            actualFixtureNames,
            "The checked-in Chummer5 fixture corpus should stay in lockstep with the mirrored legacy save set.");

        string[] sectionIds =
        [
            "profile",
            "progress",
            "rules",
            "build",
            "movement",
            "awakening",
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
            "lifestyles",
            "sources",
            "expenses",
            "calendar",
            "improvements",
            "customdatadirectorynames",
            "build-lab"
        ];

        foreach (string fileName in expectedFixtureNames)
        {
            string xml = File.ReadAllText(Path.Combine(GetLegacyFixtureDirectory(), fileName));
            ICharacterFileQueries fileQueries = new XmlCharacterFileQueries(new CharacterFileService());
            ICharacterSectionQueries sectionQueries = new XmlCharacterSectionQueries(new CharacterSectionService());
            ICharacterMetadataCommands metadataCommands = new XmlCharacterMetadataCommands(new CharacterFileService());
            WorkspaceService workspaceService = new(
                new InMemoryWorkspaceStore(),
                new RulesetWorkspaceCodecResolver(
                [
                    new Sr5WorkspaceCodec(fileQueries, sectionQueries, metadataCommands),
                    new Sr4WorkspaceCodec(),
                    CodecFactory.CreateSr6WorkspaceCodec(fileQueries, sectionQueries, metadataCommands)
                ]),
                new WorkspaceImportRulesetDetector());

            CharacterValidationResult validation = fileQueries.Validate(new CharacterDocument(xml));
            AssertEx.True(validation.IsValid, $"{fileName} should remain a valid legacy Chummer5 import fixture.");

            WorkspaceImportResult imported = workspaceService.Import(new WorkspaceImportDocument(
                xml,
                string.Empty,
                WorkspaceDocumentFormat.NativeXml));

            AssertEx.Equal(RulesetDefaults.Sr5, imported.RulesetId, $"{fileName} should import onto the SR5 ruleset lane.");
            AssertEx.True(!string.IsNullOrWhiteSpace(imported.Summary.Name), $"{fileName} should retain a summary name after import.");
            AssertEx.Equal(
                WorkspacePortabilityCompatibilityStates.Compatible,
                imported.Portability?.CompatibilityState,
                $"{fileName} should import as native governed XML without compatibility downgrade.");

            foreach (string sectionId in sectionIds)
            {
                object? section = workspaceService.GetSection(imported.Id, sectionId);
                AssertEx.True(section is not null, $"{fileName} should parse section '{sectionId}'.");
            }

            AssertEx.True(workspaceService.Save(imported.Id).Success, $"{fileName} should save after import.");

            CommandResult<WorkspaceDownloadReceipt> download = workspaceService.Download(imported.Id);
            AssertEx.True(download.Success, $"{fileName} should download after import.");
            AssertEx.Equal(WorkspaceDocumentFormat.NativeXml, download.Value?.Format, $"{fileName} should stay on the native XML lane.");
            AssertEx.True((download.Value?.DocumentLength ?? 0) > 0, $"{fileName} download should contain payload bytes.");

            CommandResult<WorkspaceExportReceipt> export = workspaceService.Export(imported.Id);
            AssertEx.True(export.Success, $"{fileName} should export after import.");
            AssertEx.True(!string.IsNullOrWhiteSpace(export.Value?.PackageId), $"{fileName} export should produce a portable package id.");
            AssertEx.True(export.Value?.Portability is not null, $"{fileName} export should include portability guidance.");

            AssertEx.True(workspaceService.Close(imported.Id), $"{fileName} should close cleanly after round-trip verification.");
        }
    }

    private static void LegacyChummer4FixtureCorpusImportsRoundTripThroughWorkspaceService()
    {
        string[] expectedFixtureNames =
        [
            "sr4-combat-adept.chum4",
            "sr4-hermetic-mage.chum4",
            "sr4-rigger-wheelman.chum4",
            "sr4-street-samurai.chum4",
            "sr4-technomancer-hacker.chum4"
        ];
        string[] actualFixtureNames = Directory.EnumerateFiles(GetSr4FixtureDirectory(), "*.chum4", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(static fileName => !string.IsNullOrWhiteSpace(fileName))
            .Cast<string>()
            .OrderBy(static fileName => fileName, StringComparer.Ordinal)
            .ToArray();

        AssertEx.SequenceEqual(
            expectedFixtureNames,
            actualFixtureNames,
            "The checked-in Chummer4 fixture corpus should stay in lockstep with the governed SR4 save set.");

        string[] sectionIds =
        [
            "profile",
            "progress",
            "rules",
            "build",
            "movement",
            "awakening",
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
            "lifestyles",
            "sources",
            "expenses",
            "calendar",
            "improvements",
            "customdatadirectorynames",
            "build-lab"
        ];

        Dictionary<string, (int Attributes, int Skills, int Contacts, int Gear, int Weapons, int Armors, int Cyberwares, int Vehicles, int Spells, int Powers, int ComplexForms, int CalendarEntries)> expectations =
            new(StringComparer.Ordinal)
            {
                ["sr4-combat-adept.chum4"] = (8, 3, 1, 1, 1, 1, 0, 0, 0, 2, 0, 0),
                ["sr4-hermetic-mage.chum4"] = (8, 3, 1, 1, 1, 1, 0, 0, 2, 0, 0, 0),
                ["sr4-rigger-wheelman.chum4"] = (8, 3, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0),
                ["sr4-street-samurai.chum4"] = (8, 4, 2, 2, 2, 1, 1, 0, 0, 0, 0, 1),
                ["sr4-technomancer-hacker.chum4"] = (8, 4, 1, 1, 1, 1, 0, 0, 0, 0, 2, 0)
            };

        foreach (string fileName in expectedFixtureNames)
        {
            string xml = File.ReadAllText(Path.Combine(GetSr4FixtureDirectory(), fileName));
            ICharacterFileQueries fileQueries = new XmlCharacterFileQueries(new CharacterFileService());
            ICharacterSectionQueries sectionQueries = new XmlCharacterSectionQueries(new CharacterSectionService());
            ICharacterMetadataCommands metadataCommands = new XmlCharacterMetadataCommands(new CharacterFileService());
            WorkspaceService workspaceService = new(
                new InMemoryWorkspaceStore(),
                new RulesetWorkspaceCodecResolver(
                [
                    new Sr4WorkspaceCodec(fileQueries, sectionQueries, metadataCommands),
                    new Sr5WorkspaceCodec(fileQueries, sectionQueries, metadataCommands),
                    CodecFactory.CreateSr6WorkspaceCodec(fileQueries, sectionQueries, metadataCommands)
                ]),
                new WorkspaceImportRulesetDetector());

            CharacterValidationResult validation = fileQueries.Validate(new CharacterDocument(xml));
            AssertEx.True(validation.IsValid, $"{fileName} should remain a valid governed SR4 import fixture.");

            WorkspaceImportResult imported = workspaceService.Import(new WorkspaceImportDocument(
                xml,
                string.Empty,
                WorkspaceDocumentFormat.NativeXml));

            AssertEx.Equal(RulesetDefaults.Sr4, imported.RulesetId, $"{fileName} should import onto the SR4 ruleset lane.");
            AssertEx.True(!string.IsNullOrWhiteSpace(imported.Summary.Name), $"{fileName} should retain a summary name after import.");
            AssertEx.Equal(
                WorkspacePortabilityCompatibilityStates.Compatible,
                imported.Portability?.CompatibilityState,
                $"{fileName} should import as native governed XML without compatibility downgrade.");

            foreach (string sectionId in sectionIds)
            {
                object? section = workspaceService.GetSection(imported.Id, sectionId);
                AssertEx.True(section is not null, $"{fileName} should parse section '{sectionId}'.");
            }

            CharacterRulesSection? rules = workspaceService.GetRules(imported.Id);
            CharacterBuildSection? build = workspaceService.GetBuild(imported.Id);
            CharacterAttributesSection? attributes = workspaceService.GetSection(imported.Id, "attributes") as CharacterAttributesSection;
            CharacterSkillsSection? skills = workspaceService.GetSkills(imported.Id);
            CharacterContactsSection? contacts = workspaceService.GetSection(imported.Id, "contacts") as CharacterContactsSection;
            CharacterInventorySection? inventory = workspaceService.GetSection(imported.Id, "inventory") as CharacterInventorySection;
            CharacterArmorsSection? armors = workspaceService.GetSection(imported.Id, "armors") as CharacterArmorsSection;
            CharacterSpellsSection? spells = workspaceService.GetSection(imported.Id, "spells") as CharacterSpellsSection;
            CharacterPowersSection? powers = workspaceService.GetSection(imported.Id, "powers") as CharacterPowersSection;
            CharacterComplexFormsSection? complexForms = workspaceService.GetSection(imported.Id, "complexforms") as CharacterComplexFormsSection;
            CharacterLifestylesSection? lifestyles = workspaceService.GetSection(imported.Id, "lifestyles") as CharacterLifestylesSection;
            CharacterCalendarSection? calendar = workspaceService.GetSection(imported.Id, "calendar") as CharacterCalendarSection;
            BuildLabConceptIntakeProjection? buildLab = workspaceService.GetSection(imported.Id, "build-lab") as BuildLabConceptIntakeProjection;

            AssertEx.NotNull(rules, $"{fileName} should expose governed SR4 rules data.");
            AssertEx.NotNull(build, $"{fileName} should expose governed SR4 build data.");
            AssertEx.NotNull(attributes, $"{fileName} should expose governed SR4 attribute data.");
            AssertEx.NotNull(skills, $"{fileName} should expose governed SR4 skill data.");
            AssertEx.NotNull(contacts, $"{fileName} should expose governed SR4 contact data.");
            AssertEx.NotNull(inventory, $"{fileName} should expose governed SR4 inventory data.");
            AssertEx.NotNull(armors, $"{fileName} should expose governed SR4 armor data.");
            AssertEx.NotNull(spells, $"{fileName} should expose governed SR4 spell data.");
            AssertEx.NotNull(powers, $"{fileName} should expose governed SR4 power data.");
            AssertEx.NotNull(complexForms, $"{fileName} should expose governed SR4 complex-form data.");
            AssertEx.NotNull(lifestyles, $"{fileName} should expose governed SR4 lifestyle data.");
            AssertEx.NotNull(calendar, $"{fileName} should expose governed SR4 calendar data.");
            AssertEx.NotNull(buildLab, $"{fileName} should expose governed SR4 Build Lab data.");

            AssertEx.Equal("SR4", rules!.GameEdition, $"{fileName} should preserve the SR4 game-edition marker.");
            AssertEx.True(!string.IsNullOrWhiteSpace(build!.BuildMethod), $"{fileName} should preserve a build method.");
            AssertEx.Equal(RulesetDefaults.Sr4, buildLab!.RulesetId, $"{fileName} should project Build Lab intake on the SR4 lane.");
            AssertEx.True(buildLab.Variants.Count > 0, $"{fileName} should surface at least one Build Lab variant.");

            (int minAttributes, int minSkills, int minContacts, int minGear, int minWeapons, int minArmors, int minCyberwares, int minVehicles, int minSpells, int minPowers, int minComplexForms, int minCalendarEntries) = expectations[fileName];
            AssertEx.True(attributes!.Count >= minAttributes, $"{fileName} should keep populated SR4 attributes.");
            AssertEx.True(skills!.Count >= minSkills, $"{fileName} should keep populated SR4 skills.");
            AssertEx.True(contacts!.Count >= minContacts, $"{fileName} should keep populated SR4 contacts.");
            AssertEx.True(inventory!.GearCount >= minGear, $"{fileName} should keep populated SR4 gear.");
            AssertEx.True(inventory.WeaponCount >= minWeapons, $"{fileName} should keep populated SR4 weapons.");
            AssertEx.True(inventory.ArmorCount >= minArmors, $"{fileName} should keep populated SR4 armor.");
            AssertEx.True(inventory.CyberwareCount >= minCyberwares, $"{fileName} should keep populated SR4 cyberware.");
            AssertEx.True(inventory.VehicleCount >= minVehicles, $"{fileName} should keep populated SR4 vehicles.");
            AssertEx.True(spells!.Count >= minSpells, $"{fileName} should keep populated SR4 spells.");
            AssertEx.True(powers!.Count >= minPowers, $"{fileName} should keep populated SR4 adept powers.");
            AssertEx.True(complexForms!.Count >= minComplexForms, $"{fileName} should keep populated SR4 complex forms.");
            AssertEx.True(calendar!.Count >= minCalendarEntries, $"{fileName} should keep populated SR4 calendar packets.");
            if (string.Equals(fileName, "sr4-combat-adept.chum4", StringComparison.Ordinal))
            {
                AssertEx.True(
                    powers.Powers.Any(static power => power.PointsPerLevel > 0m),
                    $"{fileName} should preserve SR4 adept power point costs from legacy saves.");
            }

            if (minArmors > 0)
            {
                AssertEx.True(
                    armors!.Armors.Any(static armor => !string.IsNullOrWhiteSpace(armor.ArmorValue)),
                    $"{fileName} should expose SR4 ballistic/impact armor values.");
            }

            AssertEx.True(workspaceService.Save(imported.Id).Success, $"{fileName} should save after import.");

            CommandResult<WorkspaceDownloadReceipt> download = workspaceService.Download(imported.Id);
            AssertEx.True(download.Success, $"{fileName} should download after import.");
            AssertEx.Equal(WorkspaceDocumentFormat.NativeXml, download.Value?.Format, $"{fileName} should stay on the native XML lane.");
            AssertEx.True(download.Value?.FileName?.EndsWith(".chum4", StringComparison.Ordinal) == true, $"{fileName} should preserve the .chum4 native extension.");
            AssertEx.True((download.Value?.DocumentLength ?? 0) > 0, $"{fileName} download should contain payload bytes.");

            CommandResult<WorkspaceExportReceipt> export = workspaceService.Export(imported.Id);
            AssertEx.True(export.Success, $"{fileName} should export after import.");
            AssertEx.True(!string.IsNullOrWhiteSpace(export.Value?.PackageId), $"{fileName} export should produce a portable package id.");
            AssertEx.True(export.Value?.Portability is not null, $"{fileName} export should include portability guidance.");

            AssertEx.True(workspaceService.Close(imported.Id), $"{fileName} should close cleanly after round-trip verification.");
        }
    }

    private static void ImportParityCertificationReceiptCoversLegacyAndAdjacentOracles()
    {
        string receiptPath = Path.Combine(
            GetRepositoryRoot(),
            ".codex-studio",
            "published",
            "IMPORT_PARITY_CERTIFICATION.generated.json");
        AssertEx.True(
            File.Exists(receiptPath),
            "Import parity certification receipt must exist so milestone-17 evidence is machine-readable.");

        JsonNode? payload = JsonNode.Parse(File.ReadAllText(receiptPath));
        string status = payload?["status"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? string.Empty;
        AssertEx.Equal(
            "passed",
            status,
            "Import parity certification receipt should stay in passed status for milestone-17 parity proof.");

        JsonArray? importOracles = payload?["import_oracles"] as JsonArray;
        AssertEx.True(importOracles is not null && importOracles.Count > 0, "Import parity receipt should enumerate covered legacy import oracles.");
        HashSet<string> importOracleTokens = importOracles!
            .SelectMany(static node =>
            {
                string token = ExtractOracleToken(node);
                return string.IsNullOrWhiteSpace(token)
                    ? Array.Empty<string>()
                    : [token.Trim().ToLowerInvariant()];
            })
            .ToHashSet(StringComparer.Ordinal);

        AssertEx.True(
            importOracleTokens.Any(static token => token.Contains("chummer4", StringComparison.Ordinal)),
            "Import parity receipt should include the Chummer4 oracle.");
        AssertEx.True(
            importOracleTokens.Any(static token => token.Contains("chummer5", StringComparison.Ordinal)),
            "Import parity receipt should include the Chummer5a oracle.");
        AssertEx.True(
            importOracleTokens.Any(static token => token.Contains("hero lab", StringComparison.Ordinal) || token.Contains("herolab", StringComparison.Ordinal)),
            "Import parity receipt should include the Hero Lab oracle.");

        JsonArray? adjacentOracles = payload?["adjacent_oracles"] as JsonArray;
        AssertEx.True(adjacentOracles is not null && adjacentOracles.Count > 0, "Import parity receipt should enumerate adjacent SR6 oracles.");
        HashSet<string> adjacentOracleTokens = adjacentOracles!
            .SelectMany(static node =>
            {
                string token = ExtractOracleToken(node);
                return string.IsNullOrWhiteSpace(token)
                    ? Array.Empty<string>()
                    : [token.Trim().ToLowerInvariant()];
            })
            .ToHashSet(StringComparer.Ordinal);

        AssertEx.True(
            adjacentOracleTokens.Any(static token => token.Contains("genesis", StringComparison.Ordinal)),
            "Import parity receipt should include the Genesis adjacent SR6 oracle.");
        AssertEx.True(
            adjacentOracleTokens.Any(static token => token.Contains("commlink", StringComparison.Ordinal)),
            "Import parity receipt should include the CommLink adjacent SR6 oracle.");

        static string ExtractOracleToken(JsonNode? node)
        {
            if (node is JsonObject oracleObject)
            {
                return oracleObject["name"]?.GetValue<string>()
                       ?? oracleObject["id"]?.GetValue<string>()
                       ?? string.Empty;
            }

            return node?.GetValue<string>() ?? string.Empty;
        }
    }

    private static void EngineProofPackReceiptCoversRequiredOracleSuitesAndBudgets()
    {
        string receiptPath = Path.Combine(
            GetRepositoryRoot(),
            ".codex-studio",
            "published",
            "ENGINE_PROOF_PACK.generated.json");
        AssertEx.True(
            File.Exists(receiptPath),
            "Engine proof pack receipt must exist so milestone-104 proof is machine-readable.");

        JsonNode? payload = JsonNode.Parse(File.ReadAllText(receiptPath));
        string status = payload?["status"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? string.Empty;
        AssertEx.Equal(
            "passed",
            status,
            "Engine proof pack receipt should stay in passed status for milestone-104 proof.");

        JsonArray? suites = payload?["oracle_suites"] as JsonArray;
        AssertEx.True(suites is not null && suites.Count > 0, "Engine proof pack should enumerate oracle suites.");
        JsonObject? suiteSummary = payload?["oracle_suite_summary"] as JsonObject;
        AssertEx.NotNull(suiteSummary, "Engine proof pack should publish an oracle suite summary for release-bound consumers.");
        AssertEx.Equal("passed", suiteSummary?["coverage_status"]?.GetValue<string>() ?? string.Empty, "Oracle suite summary should stay passed.");
        AssertEx.Equal(8, suiteSummary?["required_suite_count"]?.GetValue<int>() ?? 0, "Oracle suite summary should publish the required suite count.");
        AssertEx.Equal(8, suiteSummary?["published_suite_count"]?.GetValue<int>() ?? 0, "Oracle suite summary should publish the covered suite count.");
        AssertEx.Equal("promoted_desktop_release", suiteSummary?["release_scope"]?.GetValue<string>() ?? string.Empty, "Oracle suite summary should stay tied to promoted desktop releases.");

        HashSet<string> requiredSuiteIds =
        [
            "creation",
            "advancement",
            "augment",
            "matrix",
            "magic",
            "vehicle",
            "source_toggle",
            "amend_package"
        ];
        HashSet<string> foundSuiteIds = suites!
            .Select(static node => node?["id"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? string.Empty)
            .Where(static token => !string.IsNullOrWhiteSpace(token))
            .ToHashSet(StringComparer.Ordinal);

        foreach (string requiredSuiteId in requiredSuiteIds)
        {
            AssertEx.True(
                foundSuiteIds.Contains(requiredSuiteId),
                $"Engine proof pack should include oracle suite '{requiredSuiteId}'.");
            JsonObject? suiteObject = suites!
                .OfType<JsonObject>()
                .FirstOrDefault(candidate => string.Equals(
                    candidate["id"]?.GetValue<string>()?.Trim(),
                    requiredSuiteId,
                    StringComparison.OrdinalIgnoreCase));
            string suiteStatus = suiteObject?["status"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? string.Empty;
            AssertEx.Equal(
                "passed",
                suiteStatus,
                $"Engine proof pack suite '{requiredSuiteId}' should stay in passed status.");
            JsonArray? suiteEvidence = suiteObject?["evidence"] as JsonArray;
            AssertEx.True(
                suiteEvidence is not null && suiteEvidence.Count > 0,
                $"Engine proof pack suite '{requiredSuiteId}' should include evidence anchors.");
            AssertEx.True(
                (suiteObject?["fixture_count"]?.GetValue<int>() ?? 0) > 0,
                $"Engine proof pack suite '{requiredSuiteId}' should publish a positive evidence count.");
            AssertEx.True(
                !string.IsNullOrWhiteSpace(suiteObject?["coverage_focus"]?.GetValue<string>() ?? string.Empty),
                $"Engine proof pack suite '{requiredSuiteId}' should publish its coverage focus.");
        }

        JsonArray? budgetRows = payload?["performance_budgets"] as JsonArray;
        AssertEx.True(
            budgetRows is not null && budgetRows.Count > 0,
            "Engine proof pack should enumerate performance budget lanes.");
        JsonObject? budgetSummary = payload?["performance_budget_summary"] as JsonObject;
        AssertEx.NotNull(budgetSummary, "Engine proof pack should publish a performance budget summary for release-bound consumers.");
        AssertEx.Equal("passed", budgetSummary?["coverage_status"]?.GetValue<string>() ?? string.Empty, "Performance budget summary should stay passed.");
        AssertEx.Equal(5, budgetSummary?["required_budget_count"]?.GetValue<int>() ?? 0, "Performance budget summary should publish the required budget count.");
        AssertEx.Equal(5, budgetSummary?["published_budget_count"]?.GetValue<int>() ?? 0, "Performance budget summary should publish the covered budget count.");
        AssertEx.Equal("promoted_desktop_release", budgetSummary?["release_scope"]?.GetValue<string>() ?? string.Empty, "Performance budget summary should stay tied to promoted desktop releases.");

        HashSet<string> requiredBudgetIds = ["load", "explain", "diff_apply", "import", "export_prep"];
        HashSet<string> foundBudgetIds = budgetRows!
            .Select(static node => node?["id"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? string.Empty)
            .Where(static token => !string.IsNullOrWhiteSpace(token))
            .ToHashSet(StringComparer.Ordinal);

        foreach (string requiredBudgetId in requiredBudgetIds)
        {
            AssertEx.True(
                foundBudgetIds.Contains(requiredBudgetId),
                $"Engine proof pack should include budget lane '{requiredBudgetId}'.");

            JsonObject? budgetObject = budgetRows!
                .OfType<JsonObject>()
                .FirstOrDefault(candidate => string.Equals(
                    candidate["id"]?.GetValue<string>()?.Trim(),
                    requiredBudgetId,
                    StringComparison.OrdinalIgnoreCase));
            string budgetStatus = budgetObject?["status"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? string.Empty;
            AssertEx.Equal(
                "passed",
                budgetStatus,
                $"Engine proof pack budget lane '{requiredBudgetId}' should stay in passed status.");
            double maxMeanMs = budgetObject?["max_mean_milliseconds"]?.GetValue<double>() ?? 0d;
            int maxAllocatedBytes = budgetObject?["max_allocated_bytes"]?.GetValue<int>() ?? 0;
            AssertEx.True(maxMeanMs > 0d, $"Budget lane '{requiredBudgetId}' should publish a positive max mean millisecond target.");
            AssertEx.True(maxAllocatedBytes > 0, $"Budget lane '{requiredBudgetId}' should publish a positive allocation target.");
            AssertEx.Equal(
                "Benchmark budget workload",
                budgetObject?["source"]?.GetValue<string>() ?? string.Empty,
                $"Budget lane '{requiredBudgetId}' should be backed by an executable benchmark workload, not a default proof-pack target.");
            AssertEx.Equal(
                false,
                budgetObject?["missing_workload"]?.GetValue<bool>() ?? true,
                $"Budget lane '{requiredBudgetId}' should resolve to a workload in the benchmark budget file.");
            AssertEx.Equal(
                "Chummer.Benchmarks/MigrationWorkspaceBenchmarks.cs",
                budgetObject?["benchmark_workload_evidence"]?.GetValue<string>() ?? string.Empty,
                $"Budget lane '{requiredBudgetId}' should cite the benchmark workload implementation.");
            AssertEx.True(
                !string.IsNullOrWhiteSpace(budgetObject?["release_gate"]?.GetValue<string>() ?? string.Empty),
                $"Budget lane '{requiredBudgetId}' should publish its release gate.");
            AssertEx.True(
                !string.IsNullOrWhiteSpace(budgetObject?["scenario"]?.GetValue<string>() ?? string.Empty),
                $"Budget lane '{requiredBudgetId}' should publish its measured scenario.");
            AssertEx.Equal(
                false,
                budgetObject?["missing_executable_workload"]?.GetValue<bool>() ?? true,
                $"Budget lane '{requiredBudgetId}' should resolve to an executable benchmark workload.");
        }

        JsonObject? discipline = payload?["import_oracle_discipline"] as JsonObject;
        AssertEx.NotNull(discipline, "Engine proof pack should include import-oracle discipline posture.");
        string disciplineStatus = discipline?["status"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? string.Empty;
        AssertEx.Equal("passed", disciplineStatus, "Engine proof pack import-oracle discipline should stay passed.");
        AssertEx.Equal(
            "verify_closed_package_only",
            payload?["queue_completion_action"]?.GetValue<string>() ?? string.Empty,
            "Engine proof pack should mirror the Fleet queue completion action at the top level.");
        AssertEx.Equal(
            "verify_closed_package_only",
            payload?["design_queue_completion_action"]?.GetValue<string>() ?? string.Empty,
            "Engine proof pack should mirror the design queue completion action at the top level.");
        AssertEx.Equal(
            "M104 chummer6-core engine proof pack is complete; future shards must verify this receipt, queue row, design queue row, and closeout note instead of reopening the proof-pack package.",
            payload?["queue_do_not_reopen_reason"]?.GetValue<string>() ?? string.Empty,
            "Engine proof pack should mirror the Fleet queue do-not-reopen instruction at the top level.");
        AssertEx.Equal(
            "M104 chummer6-core engine proof pack is complete; future shards must verify this receipt, queue row, design queue row, and closeout note instead of reopening the proof-pack package.",
            payload?["design_queue_do_not_reopen_reason"]?.GetValue<string>() ?? string.Empty,
            "Engine proof pack should mirror the design queue do-not-reopen instruction at the top level.");
        JsonArray? queueClosureFieldDrift = payload?["queue_closure_field_drift"] as JsonArray;
        AssertEx.True(
            queueClosureFieldDrift is not null && queueClosureFieldDrift.Count == 0,
            "Engine proof pack should report no top-level queue closure field drift.");

        JsonArray? importOracles = discipline?["import_oracles"] as JsonArray;
        JsonArray? adjacentOracles = discipline?["adjacent_oracles"] as JsonArray;
        AssertEx.True(importOracles is not null && importOracles.Count > 0, "Engine proof pack should include legacy import oracle coverage.");
        AssertEx.True(adjacentOracles is not null && adjacentOracles.Count > 0, "Engine proof pack should include adjacent SR6 oracle coverage.");
        JsonObject? importCoverage = discipline?["source_receipt_coverage"] as JsonObject;
        AssertEx.NotNull(importCoverage, "Engine proof pack should surface aggregate import-oracle coverage from the source receipt.");
        AssertEx.Equal(5, importCoverage?["sources_covered"]?.GetValue<int>() ?? 0, "Import-oracle aggregate coverage should publish the covered source count.");
        AssertEx.Equal(5, importCoverage?["sources_expected"]?.GetValue<int>() ?? 0, "Import-oracle aggregate coverage should publish the expected source count.");
        AssertEx.Equal(100, importCoverage?["coverage_percent"]?.GetValue<int>() ?? 0, "Import-oracle aggregate coverage should stay fully covered.");
    }

    private static void MasterIndexDeterministicReceiptsStayBoundToParityTargets()
    {
        XmlToolCatalogService service = new(GetRepositoryRoot());
        MasterIndexResponse response = service.GetMasterIndex();

        CustomDataXmlBridgeDeterministicReceipt? customData = response.CustomDataXmlBridgeDeterministicReceipt;
        AssertEx.NotNull(customData, "Master index should publish a deterministic custom-data/XML bridge receipt.");
        AssertEx.Equal(
            "family:custom_data_xml_and_translator_bridge",
            customData?.ParityFamilyId ?? string.Empty,
            "Custom-data/XML bridge deterministic receipt should stay pinned to the parity family id.");
        AssertEx.Equal(
            response.CustomDataLanePosture,
            customData?.CustomDataLanePosture ?? string.Empty,
            "Custom-data deterministic receipt should mirror the top-level custom-data posture.");
        AssertEx.Equal(
            response.XmlBridgePosture,
            customData?.XmlBridgePosture ?? string.Empty,
            "Custom-data deterministic receipt should mirror the top-level XML bridge posture.");

        TranslatorLaneDeterministicReceipt? translator = response.TranslatorDeterministicReceipt;
        AssertEx.NotNull(translator, "Master index should publish a deterministic translator receipt.");
        AssertEx.Equal(
            "source:translator_route",
            translator?.ParityRouteId ?? string.Empty,
            "Translator deterministic receipt should stay pinned to the translator route.");
        AssertEx.Equal(
            response.TranslatorLanePosture,
            translator?.TranslatorLanePosture ?? string.Empty,
            "Translator deterministic receipt should mirror the top-level translator posture.");
        AssertEx.Equal(
            response.TranslatorBridgePosture,
            translator?.TranslatorBridgePosture ?? string.Empty,
            "Translator deterministic receipt should mirror the top-level translator bridge posture.");

        ImportOracleLaneDeterministicReceipt? importOracle = response.ImportOracleDeterministicReceipt;
        AssertEx.NotNull(importOracle, "Master index should publish a deterministic import-oracle receipt.");
        AssertEx.Equal(
            "family:legacy_and_adjacent_import_oracles",
            importOracle?.ParityFamilyId ?? string.Empty,
            "Import-oracle deterministic receipt should stay pinned to the legacy and adjacent import family.");
        AssertEx.Equal(
            response.ImportOracleLanePosture,
            importOracle?.ImportOracleLanePosture ?? string.Empty,
            "Import-oracle deterministic receipt should mirror the top-level import posture.");
        AssertEx.Equal(
            response.ImportOracleCoveragePercent,
            importOracle?.ImportOracleCoveragePercent ?? -1,
            "Import-oracle deterministic receipt should mirror the top-level import coverage percent.");
        AssertEx.Equal(
            response.AdjacentSr6OracleReceiptPosture,
            importOracle?.AdjacentSr6OracleReceiptPosture ?? string.Empty,
            "Import-oracle deterministic receipt should mirror the adjacent SR6 oracle posture.");
        AssertEx.True(
            importOracle?.ImportOracleMissingSources is not null,
            "Import-oracle deterministic receipt should always publish a missing-source list, even when empty.");
    }

    private static void DenseWorkbenchAndWorkflowReceiptsStayDeterministic()
    {
        DefaultSessionActionBudgetService actionBudgetService = new();
        SessionActionBudgetResult actionBudget = actionBudgetService.Compute(new SessionActionBudgetInput(
            ActorRef: "runner-1",
            RoundRef: "round-1",
            RulesetId: RulesetDefaults.Sr6,
            InitiativeDice: 3,
            MinorSpent: 0,
            MajorSpent: 0));

        AssertEx.NotNull(actionBudget.DeterministicReceipt, "SR6 action budgets should emit deterministic parity receipts.");
        AssertEx.Equal(
            "governed",
            actionBudget.DeterministicReceipt!.ActionBudgetPosture,
            "SR6 action-budget deterministic receipts should stay governed when affordances and source anchors are present.");
        AssertEx.SequenceEqual(
            [
                "anytime:full-defense",
                "on-turn:take-major-action",
                "on-turn:take-minor-action"
            ],
            actionBudget.DeterministicReceipt.AffordanceKeys,
            "SR6 action-budget deterministic receipts should preserve a stable affordance ordering.");
        AssertEx.SequenceEqual(
            [
                "sr6_core_anytime_major_conversion",
                "sr6_core_full_defense",
                "sr6_core_major_actions",
                "sr6_core_minor_actions"
            ],
            actionBudget.DeterministicReceipt.ReceiptSourceAnchors,
            "SR6 action-budget deterministic receipts should preserve the canonical source-anchor ordering.");
        AssertEx.SequenceEqual(
            [
                "turn-ledger-anytime-full-defense",
                "turn-ledger-on-turn-convert-four-minor-to-anytime-major",
                "turn-ledger-on-turn-take-major-action",
                "turn-ledger-on-turn-take-minor-action"
            ],
            actionBudget.DeterministicReceipt.TurnLedgerDeltaIds,
            "SR6 action-budget deterministic receipts should preserve the canonical turn-ledger ordering.");

        string xml = File.ReadAllText(Path.Combine(GetLegacyFixtureDirectory(), "Gentle Earthquake.chum5"));
        ICharacterFileQueries fileQueries = new XmlCharacterFileQueries(new CharacterFileService());
        ICharacterSectionQueries sectionQueries = new XmlCharacterSectionQueries(new CharacterSectionService());
        ICharacterMetadataCommands metadataCommands = new XmlCharacterMetadataCommands(new CharacterFileService());
        WorkspaceService workspaceService = new(
            new InMemoryWorkspaceStore(),
            new RulesetWorkspaceCodecResolver(
            [
                new Sr5WorkspaceCodec(fileQueries, sectionQueries, metadataCommands),
                new Sr4WorkspaceCodec(),
                CodecFactory.CreateSr6WorkspaceCodec(fileQueries, sectionQueries, metadataCommands)
            ]),
            new WorkspaceImportRulesetDetector());

        WorkspaceImportResult imported = workspaceService.Import(new WorkspaceImportDocument(
            xml,
            string.Empty,
            WorkspaceDocumentFormat.NativeXml));
        CharacterProgressSection? progress = workspaceService.GetProgress(imported.Id);
        CharacterContactsSection? contacts = workspaceService.GetSection(imported.Id, "contacts") as CharacterContactsSection;
        CharacterLifestylesSection? lifestyles = workspaceService.GetSection(imported.Id, "lifestyles") as CharacterLifestylesSection;

        AssertEx.NotNull(imported.WorkflowDeterministicReceipt, "Workspace imports should emit workflow-state deterministic receipts.");
        AssertEx.NotNull(progress, "The governed SR5 fixture should expose progress data.");
        AssertEx.NotNull(contacts, "The governed SR5 fixture should expose contact data.");
        AssertEx.NotNull(lifestyles, "The governed SR5 fixture should expose lifestyle data.");
        AssertEx.Equal(
            "governed",
            imported.WorkflowDeterministicReceipt!.WorkflowStatePosture,
            "Workflow-state deterministic receipts should stay governed for the checked-in SR5 parity fixture.");
        AssertEx.Equal(
            100,
            imported.WorkflowDeterministicReceipt.CoveragePercent,
            "Workflow-state deterministic receipts should report full coverage when progress, contacts, lifestyles, and notes surfaces all resolve.");
        AssertEx.Equal(
            "workflow-state-sr5-d201a7b40170",
            imported.WorkflowDeterministicReceipt.ReceiptScopeId,
            "Workflow-state deterministic receipts should publish a content-addressed proof scope for the governed SR5 parity fixture.");
        AssertEx.SequenceEqual(
            [
                "workflow:workflow-state",
                "workflow:contacts",
                "workflow:lifestyles",
                "workflow:notes"
            ],
            imported.WorkflowDeterministicReceipt.CoveredWorkflowRouteIds,
            "Workflow-state deterministic receipts should expose direct workflow-route coverage in deterministic order.");
        AssertEx.SequenceEqual(
            Array.Empty<string>(),
            imported.WorkflowDeterministicReceipt.MissingWorkflowRouteIds,
            "Governed workflow-state receipts should not report missing direct workflow routes.");
        AssertEx.Equal(
            progress!.InitiateGrade,
            imported.WorkflowDeterministicReceipt.InitiateGrade,
            "Workflow-state deterministic receipts should project the same initiate grade exposed by the workspace progress section.");
        AssertEx.Equal(
            contacts!.Count,
            imported.WorkflowDeterministicReceipt.ContactCount,
            "Workflow-state deterministic receipts should project the same contact count exposed by the workspace contacts section.");
        AssertEx.Equal(
            lifestyles!.Count,
            imported.WorkflowDeterministicReceipt.LifestyleCount,
            "Workflow-state deterministic receipts should project the same lifestyle count exposed by the workspace lifestyles section.");
        AssertEx.True(
            imported.WorkflowDeterministicReceipt.HasNotesField,
            "Workflow-state deterministic receipts should confirm that character notes remain present on the SR5 parity fixture.");
        AssertEx.True(
            imported.WorkflowDeterministicReceipt.HasGameNotesField,
            "Workflow-state deterministic receipts should confirm that gameplay notes remain present on the SR5 parity fixture.");

        WorkspaceImportResult repeatedImport = workspaceService.Import(new WorkspaceImportDocument(
            xml,
            string.Empty,
            WorkspaceDocumentFormat.NativeXml));
        AssertEx.True(
            !string.Equals(imported.Id.Value, repeatedImport.Id.Value, StringComparison.Ordinal),
            "Repeated imports should still materialize distinct workspace instances.");
        AssertEx.Equal(
            imported.ImportReceiptId,
            repeatedImport.ImportReceiptId,
            "Import receipt ids should stay content-addressed instead of drifting with transient workspace ids.");
        AssertEx.Equal(
            imported.WorkflowDeterministicReceipt.ReceiptId,
            repeatedImport.WorkflowDeterministicReceipt?.ReceiptId,
            "Workflow-state deterministic receipt ids should stay content-addressed instead of drifting with transient workspace ids.");

        CommandResult<WorkspaceSaveReceipt> save = workspaceService.Save(imported.Id);
        AssertEx.True(save.Success, "Workspace saves should succeed for the SR5 parity fixture.");
        AssertEx.True(!string.IsNullOrWhiteSpace(save.Value?.ReceiptId), "Workspace saves should emit a deterministic receipt id.");
        AssertEx.NotNull(save.Value?.WorkflowDeterministicReceipt, "Workspace saves should emit workflow-state deterministic receipts.");

        CommandResult<WorkspaceDownloadReceipt> download = workspaceService.Download(imported.Id);
        AssertEx.True(download.Success, "Workspace downloads should succeed for the SR5 parity fixture.");
        AssertEx.True(!string.IsNullOrWhiteSpace(download.Value?.ReceiptId), "Workspace downloads should emit a deterministic receipt id.");
        AssertEx.NotNull(download.Value?.WorkflowDeterministicReceipt, "Workspace downloads should emit workflow-state deterministic receipts.");

        CommandResult<WorkspaceExportReceipt> export = workspaceService.Export(imported.Id);
        AssertEx.True(export.Success, "Workspace exports should succeed for the SR5 parity fixture.");
        AssertEx.True(!string.IsNullOrWhiteSpace(export.Value?.PackageId), "Workspace exports should keep emitting portable package ids.");
        AssertEx.NotNull(export.Value?.WorkflowDeterministicReceipt, "Workspace exports should emit workflow-state deterministic receipts.");
        AssertEx.Equal(
            export.Value!.PackageId,
            export.Value.WorkflowDeterministicReceipt!.ReceiptId,
            "Workspace export workflow-state receipts should stay anchored to the portable package id.");

        CommandResult<WorkspacePrintReceipt> print = workspaceService.Print(imported.Id);
        AssertEx.True(print.Success, "Workspace print flows should succeed for the SR5 parity fixture.");
        AssertEx.True(!string.IsNullOrWhiteSpace(print.Value?.ReceiptId), "Workspace print flows should emit a deterministic receipt id.");
        AssertEx.NotNull(print.Value?.WorkflowDeterministicReceipt, "Workspace print flows should emit workflow-state deterministic receipts.");

        AssertEx.True(workspaceService.Close(imported.Id), "The SR5 parity fixture workspace should close cleanly after workflow-state receipt verification.");
    }

    private static void Sr6CombatRoundActionEconomyPublishesAnchoredTurnLedgerProof()
    {
        DefaultSessionActionBudgetService actionBudgetService = new();
        SessionActionBudgetResult actionBudget = actionBudgetService.Compute(new SessionActionBudgetInput(
            ActorRef: "runner-1",
            RoundRef: "round-1",
            RulesetId: RulesetDefaults.Sr6,
            InitiativeDice: 3));

        AssertEx.NotNull(actionBudget.DeterministicReceipt, "SR6 combat-round action budgets should emit deterministic proof.");
        AssertEx.Equal(
            "governed",
            actionBudget.DeterministicReceipt!.ActionBudgetPosture,
            "SR6 combat-round proof should stay governed when turn-ledger previews and source-anchor receipts are present.");
        AssertEx.Equal(
            4,
            actionBudget.TurnLedger.Count,
            "SR6 combat-round proof should expose three base action previews and the anytime-major conversion preview.");
        AssertEx.Equal(
            4,
            actionBudget.DeterministicReceipt.SourceAnchorReceiptCount,
            "Every default SR6 receipt should stay backed by a source-anchor object.");
        AssertEx.Equal(
            100,
            actionBudget.DeterministicReceipt.CoveragePercent,
            "SR6 combat-round proof should carry full direct workflow-route coverage when initiative, actions, turn-ledger previews, and rules references all resolve.");
        AssertEx.SequenceEqual(
            [
                "workflow:initiative",
                "workflow:actions",
                "workflow:turn-ledger",
                "workflow:rules-reference"
            ],
            actionBudget.DeterministicReceipt.CoveredWorkflowRouteIds,
            "SR6 combat-round proof should expose the canonical direct workflow routes in deterministic order.");
        AssertEx.Equal(
            0,
            actionBudget.DeterministicReceipt.MissingSourceAnchorReceiptCount,
            "Governed SR6 combat-round proof should not drop source-anchor objects.");

        SessionTurnLedgerDelta conversionDelta = actionBudget.TurnLedger.Single(delta => string.Equals(delta.ActionKey, "convert-four-minor-to-anytime-major", StringComparison.Ordinal));
        AssertEx.Equal(
            SessionTurnLedgerDeltaStates.Previewable,
            conversionDelta.State,
            "The anytime-major conversion preview should be previewable when four minor actions remain.");
        AssertEx.Equal(
            2,
            conversionDelta.MajorAvailableAfter,
            "The conversion preview should show the extra anytime major before mutation.");
        AssertEx.SequenceEqual(
            [
                "sr6_core_anytime_major_conversion",
                "sr6_core_minor_actions"
            ],
            conversionDelta.ReceiptSourceAnchorRefs,
            "The conversion preview should cite both the conversion and minor-action source anchors.");
    }

    private static void Sr6CombatRoundActionEconomyDowngradesWhenSourceAnchorReceiptsGoMissing()
    {
        DefaultSessionActionBudgetService actionBudgetService = new();
        SessionActionBudgetResult actionBudget = actionBudgetService.Compute(new SessionActionBudgetInput(
            ActorRef: "runner-2",
            RoundRef: "round-2",
            RulesetId: RulesetDefaults.Sr6,
            InitiativeDice: 3,
            Receipts:
            [
                new SessionActionBudgetReceipt(
                    SourceAnchorRef: "sr6_core_major_actions",
                    SummaryKey: "session.action-budget.receipt.sr6.major-actions"),
                new SessionActionBudgetReceipt(
                    SourceAnchorRef: "sr6_core_minor_actions",
                    SummaryKey: "session.action-budget.receipt.sr6.minor-actions")
            ]));

        AssertEx.NotNull(actionBudget.DeterministicReceipt, "Custom SR6 action-budget receipts should still emit deterministic proof.");
        AssertEx.Equal(
            "stale",
            actionBudget.DeterministicReceipt!.ActionBudgetPosture,
            "SR6 combat-round proof should fail closed when receipt refs lose their source-anchor objects.");
        AssertEx.Equal(
            2,
            actionBudget.DeterministicReceipt.MissingSourceAnchorReceiptCount,
            "The deterministic receipt should count missing source-anchor objects explicitly.");
        SessionTurnLedgerDelta takeMajorDelta = actionBudget.TurnLedger.Single(delta => string.Equals(delta.ActionKey, "take-major-action", StringComparison.Ordinal));
        SessionTurnLedgerDelta takeMinorDelta = actionBudget.TurnLedger.Single(delta => string.Equals(delta.ActionKey, "take-minor-action", StringComparison.Ordinal));
        SessionTurnLedgerDelta fullDefenseDelta = actionBudget.TurnLedger.Single(delta => string.Equals(delta.ActionKey, "full-defense", StringComparison.Ordinal));
        SessionTurnLedgerDelta conversionDelta = actionBudget.TurnLedger.Single(delta => string.Equals(delta.ActionKey, "convert-four-minor-to-anytime-major", StringComparison.Ordinal));
        AssertEx.SequenceEqual(
            Array.Empty<string>(),
            takeMajorDelta.ReceiptSourceAnchorRefs,
            "Action previews should not cite source-anchor refs when the backing receipt payload is missing.");
        AssertEx.SequenceEqual(
            Array.Empty<string>(),
            takeMinorDelta.ReceiptSourceAnchorRefs,
            "Minor-action previews should not cite source-anchor refs when the backing receipt payload is missing.");
        AssertEx.SequenceEqual(
            Array.Empty<string>(),
            fullDefenseDelta.ReceiptSourceAnchorRefs,
            "Full-defense previews should not cite source-anchor refs when the backing receipt payload is missing.");
        AssertEx.SequenceEqual(
            Array.Empty<string>(),
            conversionDelta.ReceiptSourceAnchorRefs,
            "Conversion previews should not cite source-anchor refs when the backing receipt payload is missing.");
    }

    private static void Sr6CombatRoundActionEconomyDowngradesWhenRequiredTurnLedgerAnchorsAreMissing()
    {
        DefaultSessionActionBudgetService actionBudgetService = new();
        SessionActionBudgetResult actionBudget = actionBudgetService.Compute(new SessionActionBudgetInput(
            ActorRef: "runner-3",
            RoundRef: "round-3",
            RulesetId: RulesetDefaults.Sr6,
            InitiativeDice: 3,
            Receipts:
            [
                new SessionActionBudgetReceipt(
                    SourceAnchorRef: "sr6_core_major_actions",
                    SummaryKey: "session.action-budget.receipt.sr6.major-actions",
                    SourceAnchor: new SourceAnchor(
                        Id: "sr6_core_major_actions",
                        RulesetId: RulesetDefaults.Sr6,
                        SourcePackRef: "sr6-core",
                        Locale: "en-US",
                        Page: 41,
                        SectionHint: "Major Actions",
                        AnchorKey: "sr6_core_major_actions")),
                new SessionActionBudgetReceipt(
                    SourceAnchorRef: "sr6_core_minor_actions",
                    SummaryKey: "session.action-budget.receipt.sr6.minor-actions",
                    SourceAnchor: new SourceAnchor(
                        Id: "sr6_core_minor_actions",
                        RulesetId: RulesetDefaults.Sr6,
                        SourcePackRef: "sr6-core",
                        Locale: "en-US",
                        Page: 42,
                        SectionHint: "Minor Actions",
                        AnchorKey: "sr6_core_minor_actions"))
            ]));

        AssertEx.NotNull(actionBudget.DeterministicReceipt, "Partially anchored SR6 action-budget receipts should still emit deterministic proof.");
        AssertEx.Equal(
            "stale",
            actionBudget.DeterministicReceipt!.ActionBudgetPosture,
            "SR6 combat-round proof should fail closed when promoted turn-ledger previews lose required source-anchor refs.");
        AssertEx.Equal(
            2,
            actionBudget.DeterministicReceipt.SourceAnchorReceiptCount,
            "The deterministic receipt should preserve the count of anchored custom receipt objects.");
        AssertEx.Equal(
            0,
            actionBudget.DeterministicReceipt.MissingSourceAnchorReceiptCount,
            "The failure mode here is missing required turn-ledger refs, not missing source-anchor objects.");

        SessionTurnLedgerDelta fullDefenseDelta = actionBudget.TurnLedger.Single(delta => string.Equals(delta.ActionKey, "full-defense", StringComparison.Ordinal));
        SessionTurnLedgerDelta conversionDelta = actionBudget.TurnLedger.Single(delta => string.Equals(delta.ActionKey, "convert-four-minor-to-anytime-major", StringComparison.Ordinal));
        AssertEx.SequenceEqual(
            [
                "sr6_core_minor_actions"
            ],
            fullDefenseDelta.ReceiptSourceAnchorRefs,
            "The full-defense preview should surface the surviving minor-action anchor when the dedicated full-defense anchor is missing.");
        AssertEx.SequenceEqual(
            [
                "sr6_core_minor_actions"
            ],
            conversionDelta.ReceiptSourceAnchorRefs,
            "The conversion preview should surface the surviving minor-action anchor when the dedicated conversion anchor is missing.");
    }

    private static void ExportPrintSupplementAndRuleEnvironmentReceiptsStayDeterministic()
    {
        XmlToolCatalogService toolCatalogService = new(GetRepositoryRoot());
        MasterIndexResponse masterIndex = toolCatalogService.GetMasterIndex();

        AssertEx.NotNull(masterIndex.Sr6SuccessorDeterministicReceipt, "Master index should emit deterministic successor-lane receipts.");
        AssertEx.Equal(
            "family:sr6_supplements_designers_and_house_rules",
            masterIndex.Sr6SuccessorDeterministicReceipt!.ParityFamilyId,
            "Successor-lane deterministic receipts should stay bound to the SR6 supplements/designers/house-rules parity family.");
        AssertEx.Equal(
            masterIndex.Sr6SupplementLanePosture,
            masterIndex.Sr6SuccessorDeterministicReceipt.Sr6SupplementLanePosture,
            "Successor-lane deterministic receipts should mirror the supplement posture published by the master index.");
        AssertEx.Equal(
            masterIndex.Sr6SuccessorLaneReceipt,
            masterIndex.Sr6SuccessorDeterministicReceipt.Sr6SuccessorLaneReceipt,
            "Successor-lane deterministic receipts should mirror the published successor summary receipt.");
        AssertEx.Equal(
            masterIndex.OnlineStorageCoveragePercent,
            masterIndex.Sr6SuccessorDeterministicReceipt.OnlineStorageCoveragePercent,
            "Successor-lane deterministic receipts should mirror the online-storage coverage percentage.");
        string xml = File.ReadAllText(Path.Combine(GetLegacyFixtureDirectory(), "Gentle Earthquake.chum5"));
        ICharacterFileQueries fileQueries = new XmlCharacterFileQueries(new CharacterFileService());
        ICharacterSectionQueries sectionQueries = new XmlCharacterSectionQueries(new CharacterSectionService());
        ICharacterMetadataCommands metadataCommands = new XmlCharacterMetadataCommands(new CharacterFileService());
        WorkspaceService workspaceService = new(
            new InMemoryWorkspaceStore(),
            new RulesetWorkspaceCodecResolver(
            [
                new Sr5WorkspaceCodec(fileQueries, sectionQueries, metadataCommands),
                new Sr4WorkspaceCodec(),
                CodecFactory.CreateSr6WorkspaceCodec(fileQueries, sectionQueries, metadataCommands)
            ]),
            new WorkspaceImportRulesetDetector());
        WorkspaceImportResult imported = workspaceService.Import(new WorkspaceImportDocument(
            xml,
            string.Empty,
            WorkspaceDocumentFormat.NativeXml));

        CommandResult<WorkspaceExportReceipt> export = workspaceService.Export(imported.Id);
        AssertEx.True(export.Success, "Workspace exports should succeed for the governed SR5 parity fixture.");
        AssertEx.NotNull(export.Value?.ExchangeDeterministicReceipt, "Workspace exports should emit deterministic exchange receipts.");
        AssertEx.Equal(
            "family:sheet_export_print_viewer_and_exchange",
            export.Value!.ExchangeDeterministicReceipt!.ParityFamilyId,
            "Workspace export exchange receipts should stay bound to the export/print/viewer parity family.");
        AssertEx.Equal(
            "governed",
            export.Value.ExchangeDeterministicReceipt.RuleEnvironmentPosture,
            "Workspace export exchange receipts should keep the governed rule-environment posture from the checked-in SR5 fixture.");

        CommandResult<WorkspacePrintReceipt> print = workspaceService.Print(imported.Id);
        AssertEx.True(print.Success, "Workspace print flows should succeed for the governed SR5 parity fixture.");
        AssertEx.NotNull(print.Value?.ExchangeDeterministicReceipt, "Workspace print flows should emit deterministic exchange receipts.");
        AssertEx.Equal(
            export.Value.ExchangeDeterministicReceipt.RuleEnvironmentFingerprint,
            print.Value!.ExchangeDeterministicReceipt!.RuleEnvironmentFingerprint,
            "Workspace export and print exchange receipts should keep the same deterministic rule-environment fingerprint.");
        AssertEx.Equal(
            export.Value.ExchangeDeterministicReceipt.RuleEnvironmentSummary,
            print.Value.ExchangeDeterministicReceipt.RuleEnvironmentSummary,
            "Workspace export and print exchange receipts should keep the same deterministic rule-environment summary.");
        AssertEx.SequenceEqual(
            export.Value.ExchangeDeterministicReceipt.BannedWareGrades,
            print.Value.ExchangeDeterministicReceipt.BannedWareGrades,
            "Workspace export and print exchange receipts should preserve canonical banned-ware grade ordering.");

        AssertEx.True(workspaceService.Close(imported.Id), "The SR5 parity fixture workspace should close cleanly after export/print rule-environment receipt verification.");
    }

    private static void WorkspaceExportPortabilityReceiptsCoverAllGovernedOutputLanes()
    {
        string xml = File.ReadAllText(Path.Combine(GetLegacyFixtureDirectory(), "Gentle Earthquake.chum5"));
        ICharacterFileQueries fileQueries = new XmlCharacterFileQueries(new CharacterFileService());
        ICharacterSectionQueries sectionQueries = new XmlCharacterSectionQueries(new CharacterSectionService());
        ICharacterMetadataCommands metadataCommands = new XmlCharacterMetadataCommands(new CharacterFileService());
        WorkspaceService workspaceService = new(
            new InMemoryWorkspaceStore(),
            new RulesetWorkspaceCodecResolver(
            [
                new Sr5WorkspaceCodec(fileQueries, sectionQueries, metadataCommands),
                new Sr4WorkspaceCodec(),
                CodecFactory.CreateSr6WorkspaceCodec(fileQueries, sectionQueries, metadataCommands)
            ]),
            new WorkspaceImportRulesetDetector());
        WorkspaceImportResult imported = workspaceService.Import(new WorkspaceImportDocument(
            xml,
            string.Empty,
            WorkspaceDocumentFormat.NativeXml));

        CommandResult<WorkspaceExportReceipt> export = workspaceService.Export(imported.Id);

        AssertEx.True(export.Success, "Workspace export should succeed for the governed codec fixture.");
        AssertEx.NotNull(export.Value?.Portability, "Workspace export should emit a governed portability receipt.");
        AssertEx.NotNull(export.Value?.Portability?.RelatedOutputs, "Workspace export should emit per-output portability receipts.");
        AssertEx.Equal(5, export.Value!.Portability!.RelatedOutputs!.Count, "Workspace export should cover dossier, campaign, replay, recap, and external exchange outputs.");
        AssertEx.SequenceEqual(
            [
                WorkspacePortabilityOutputKinds.CampaignBundle,
                WorkspacePortabilityOutputKinds.ExternalExchange,
                WorkspacePortabilityOutputKinds.PortableDossier,
                WorkspacePortabilityOutputKinds.ReplayTimeline,
                WorkspacePortabilityOutputKinds.SessionRecap
            ],
            export.Value.Portability.RelatedOutputs
                .Select(static output => output.OutputKind)
                .OrderBy(static outputKind => outputKind, StringComparer.Ordinal)
                .ToArray(),
            "Workspace export should keep the successor output kinds explicit and deterministic.");
        AssertEx.True(
            export.Value.Portability.RelatedOutputs.All(static output =>
                output.Lineage.Count == 3
                && string.Equals(output.Compatibility.State, WorkspacePortabilityCompatibilityStates.Compatible, StringComparison.Ordinal)
                && string.Equals(output.Loss.State, WorkspacePortabilityLossStates.None, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(output.Provenance.ReceiptId)
                && output.PortabilityEnvelope.SupportedExchangeModes.Count > 0
                && string.Equals(output.Revocation.State, WorkspacePortabilityRevocationStates.Revocable, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(output.Revocation.FamilyId)),
            "Every related output receipt should carry lineage, compatibility, loss, provenance, portability envelope, and revocation payloads.");
        WorkspacePortabilityRelatedOutputReceipt? campaign = export.Value.Portability.RelatedOutputs
            .FirstOrDefault(static output => string.Equals(output.OutputKind, WorkspacePortabilityOutputKinds.CampaignBundle, StringComparison.Ordinal));
        WorkspacePortabilityRelatedOutputReceipt? replay = export.Value.Portability.RelatedOutputs
            .FirstOrDefault(static output => string.Equals(output.OutputKind, WorkspacePortabilityOutputKinds.ReplayTimeline, StringComparison.Ordinal));
        WorkspacePortabilityRelatedOutputReceipt? recap = export.Value.Portability.RelatedOutputs
            .FirstOrDefault(static output => string.Equals(output.OutputKind, WorkspacePortabilityOutputKinds.SessionRecap, StringComparison.Ordinal));
        WorkspacePortabilityRelatedOutputReceipt? external = export.Value.Portability.RelatedOutputs
            .FirstOrDefault(static output => string.Equals(output.OutputKind, WorkspacePortabilityOutputKinds.ExternalExchange, StringComparison.Ordinal));
        AssertEx.NotNull(campaign, "Campaign bundle portability receipt should be present.");
        AssertEx.NotNull(replay, "Replay timeline portability receipt should be present.");
        AssertEx.NotNull(recap, "Session recap portability receipt should be present.");
        AssertEx.NotNull(external, "External exchange portability receipt should be present.");
        AssertEx.Equal("workflow.campaign.bundle", campaign!.WorkflowId, "Campaign bundle receipt should publish the canonical workflow id.");
        AssertEx.True(campaign.Summary.Contains("Campaign federation", StringComparison.Ordinal), "Campaign bundle receipt should keep campaign federation guidance explicit.");
        AssertEx.Equal("workspace-portability:campaign-bundle", campaign.Revocation.FamilyId, "Campaign bundle receipt should publish the canonical revocation family.");
        AssertEx.Equal("workflow.replay.timeline", replay!.WorkflowId, "Replay timeline receipt should publish the canonical workflow id.");
        AssertEx.SequenceEqual(
            [WorkspacePortabilityExchangeModes.InspectOnly, WorkspacePortabilityExchangeModes.Merge],
            replay.PortabilityEnvelope.SupportedExchangeModes.ToArray(),
            "Replay timeline receipt should stay inspect-or-merge only.");
        AssertEx.Equal("workspace-portability:replay-timeline", replay.Revocation.FamilyId, "Replay timeline receipt should publish the canonical revocation family.");
        AssertEx.Equal("workflow.recap.session", recap!.WorkflowId, "Session recap receipt should publish the canonical workflow id.");
        AssertEx.True(recap.Summary.Contains("Session recap", StringComparison.Ordinal), "Session recap receipt should keep recap guidance explicit.");
        AssertEx.Equal("workspace-portability:session-recap", recap.Revocation.FamilyId, "Session recap receipt should publish the canonical revocation family.");
        AssertEx.Equal("workflow.exchange.external", external!.WorkflowId, "External exchange receipt should publish the canonical workflow id.");
        AssertEx.True(external.Summary.Contains("External exchange", StringComparison.Ordinal), "External exchange receipt should keep downstream exchange guidance explicit.");
        AssertEx.Equal("workspace-portability:external-exchange", external.Revocation.FamilyId, "External exchange receipt should publish the canonical revocation family.");
    }

    private static void BuildLabCreateSurfaceIsExposedAcrossRulesets()
    {
        IReadOnlyList<NavigationTabDefinition> hostingTabs = NavigationTabCatalog.ForRuleset(RulesetDefaults.Sr5);
        IReadOnlyList<WorkspaceSurfaceActionDefinition> hostingActions = WorkspaceSurfaceActionCatalog.ForRuleset(RulesetDefaults.Sr5);
        IReadOnlyList<NavigationTabDefinition> sr4Tabs = new Sr4RulesetShellDefinitionProvider().GetNavigationTabs();
        IReadOnlyList<NavigationTabDefinition> sr5Tabs = new Sr5RulesetShellDefinitionProvider().GetNavigationTabs();
        IReadOnlyList<NavigationTabDefinition> sr6Tabs = new Sr6RulesetShellDefinitionProvider().GetNavigationTabs();
        IReadOnlyList<WorkspaceSurfaceActionDefinition> sr4Actions = new Sr4RulesetCatalogProvider().GetWorkspaceActions();
        IReadOnlyList<WorkspaceSurfaceActionDefinition> sr5Actions = new Sr5RulesetCatalogProvider().GetWorkspaceActions();
        IReadOnlyList<WorkspaceSurfaceActionDefinition> sr6Actions = new Sr6RulesetCatalogProvider().GetWorkspaceActions();
        IReadOnlyList<WorkflowSurfaceDefinition> sr4Surfaces = new Sr4RulesetCatalogProvider().GetWorkflowSurfaces();
        IReadOnlyList<WorkflowSurfaceDefinition> sr5Surfaces = new Sr5RulesetCatalogProvider().GetWorkflowSurfaces();
        IReadOnlyList<WorkflowSurfaceDefinition> sr6Surfaces = new Sr6RulesetCatalogProvider().GetWorkflowSurfaces();

        AssertEx.True(
            hostingTabs.Any(static tab => string.Equals(tab.Id, "tab-create", StringComparison.Ordinal) && string.Equals(tab.SectionId, "build-lab", StringComparison.Ordinal)),
            "Hosted shell catalogs should expose the Build Lab create tab.");
        AssertEx.True(
            hostingActions.Any(static action => string.Equals(action.Id, "tab-create.intake", StringComparison.Ordinal) && string.Equals(action.TargetId, "build-lab", StringComparison.Ordinal)),
            "Hosted shell catalogs should expose the Build Lab intake action.");
        AssertEx.True(sr4Tabs.Any(static tab => string.Equals(tab.Id, "tab-create", StringComparison.Ordinal)), "SR4 ruleset tabs should expose the Build Lab create tab.");
        AssertEx.True(sr5Tabs.Any(static tab => string.Equals(tab.Id, "tab-create", StringComparison.Ordinal)), "SR5 ruleset tabs should expose the Build Lab create tab.");
        AssertEx.True(sr6Tabs.Any(static tab => string.Equals(tab.Id, "tab-create", StringComparison.Ordinal)), "SR6 ruleset tabs should expose the Build Lab create tab.");
        AssertEx.True(sr4Actions.Any(static action => string.Equals(action.Id, "tab-create.intake", StringComparison.Ordinal)), "SR4 ruleset actions should expose the Build Lab intake action.");
        AssertEx.True(sr5Actions.Any(static action => string.Equals(action.Id, "tab-create.intake", StringComparison.Ordinal)), "SR5 ruleset actions should expose the Build Lab intake action.");
        AssertEx.True(sr6Actions.Any(static action => string.Equals(action.Id, "tab-create.intake", StringComparison.Ordinal)), "SR6 ruleset actions should expose the Build Lab intake action.");
        AssertEx.True(sr4Tabs.Any(static tab => string.Equals(tab.Id, "tab-qualities", StringComparison.Ordinal)), "SR4 ruleset tabs should expose the Qualities edit tab.");
        AssertEx.True(sr4Actions.Any(static action => string.Equals(action.Id, "tab-qualities.qualities", StringComparison.Ordinal)), "SR4 ruleset actions should expose the Qualities edit action.");
        AssertEx.True(sr4Surfaces.Any(static surface => string.Equals(surface.SurfaceId, "sr4.career.section", StringComparison.Ordinal) && surface.ActionIds.Contains("tab-create.intake")), "SR4 workflow surfaces should route the Build Lab intake action through the career workbench.");
        AssertEx.True(sr5Surfaces.Any(static surface => string.Equals(surface.SurfaceId, "sr5.career.section", StringComparison.Ordinal) && surface.ActionIds.Contains("tab-create.intake")), "SR5 workflow surfaces should route the Build Lab intake action through the career workbench.");
        AssertEx.True(sr6Surfaces.Any(static surface => string.Equals(surface.SurfaceId, "sr6.career.section", StringComparison.Ordinal) && surface.ActionIds.Contains("tab-create.intake")), "SR6 workflow surfaces should route the Build Lab intake action through the career workbench.");
    }

    private static void Sr4AndSr6CodecsExposeBuildLabSections()
    {
        const string xml = "<character><name>Codec Runner</name><alias>Runner</alias><metatype>Human</metatype><buildmethod>Priority</buildmethod><createdversion>1.0</createdversion><appversion>1.0</appversion><karma>0</karma><nuyen>0</nuyen><created>True</created></character>";
        BuildLabConceptIntakeProjection? sr4Projection = new Sr4WorkspaceCodec().ParseSection(
            "build-lab",
            new WorkspacePayloadEnvelope(RulesetDefaults.Sr4, 1, Sr4WorkspaceCodec.Sr4PayloadKind, xml)) as BuildLabConceptIntakeProjection;
        BuildLabConceptIntakeProjection? sr6Projection = CodecFactory.CreateSr6WorkspaceCodec().ParseSection(
            "build-lab",
            new WorkspacePayloadEnvelope(RulesetDefaults.Sr6, 1, Sr6WorkspaceCodec.Sr6PayloadKind, xml)) as BuildLabConceptIntakeProjection;

        AssertEx.NotNull(sr4Projection, "SR4 codecs should expose a Build Lab projection.");
        AssertEx.NotNull(sr6Projection, "SR6 codecs should expose a Build Lab projection.");
        AssertEx.Equal("sr4", sr4Projection!.RulesetId, "SR4 Build Lab projection should keep the SR4 ruleset id.");
        AssertEx.Equal("sr6", sr6Projection!.RulesetId, "SR6 Build Lab projection should keep the SR6 ruleset id.");
        AssertEx.True(sr4Projection.Variants.Count > 0, "SR4 Build Lab projection should surface at least one variant.");
        AssertEx.True(sr6Projection.Variants.Count > 0, "SR6 Build Lab projection should surface at least one variant.");
    }

    private static void ValidationSummaryAndExplainHookCompositionStayDeterministic()
    {
        DefaultExplainHookComposer explainHookComposer = new();
        DefaultValidationSummaryService validationSummaryService = new();

        ExplainHookReference ledgerExplain = explainHookComposer.CreateReference(
            targetKind: "ledger-entry",
            targetId: "ledger-2",
            traceId: "trace-ledger-2",
            subjectId: "ledger-2",
            capabilityId: "validate.choice",
            providerId: "provider.alpha",
            packId: "pack.alpha",
            runtimeFingerprint: "sha256:runtime-1");
        ExplainHookReference timelineExplain = explainHookComposer.CreateReference(
            targetKind: "timeline-event",
            targetId: "timeline-2",
            traceId: "trace-timeline-2",
            subjectId: "timeline-2",
            capabilityId: "validate.choice",
            providerId: "provider.alpha",
            packId: "pack.alpha",
            runtimeFingerprint: "sha256:runtime-1");
        ExplainHookComposition composition = explainHookComposer.Compose(
            compositionId: "validation-run",
            attachments:
            [
                new ExplainHookAttachment("timeline-event", "timeline-2", timelineExplain),
                new ExplainHookAttachment("ledger-entry", "ledger-2", ledgerExplain),
                new ExplainHookAttachment("timeline-event", "timeline-2", timelineExplain)
            ]);

        ValidationSummary summary = validationSummaryService.BuildSummary(
            scopeKind: "Session",
            scopeId: "session-7",
            diagnostics:
            [
                new RulesetCapabilityDiagnostic(
                    Code: "journal.timeline.ledger-missing",
                    Message: "journal.timeline.ledger-missing",
                    Severity: RulesetCapabilityDiagnosticSeverities.Warning,
                    MessageKey: "journal.timeline.ledger-missing",
                    MessageParameters:
                    [
                        new RulesetExplainParameter("subjectId", RulesetCapabilityBridge.FromObject("timeline-2")),
                        new RulesetExplainParameter("providerId", RulesetCapabilityBridge.FromObject("provider.alpha")),
                        new RulesetExplainParameter("packId", RulesetCapabilityBridge.FromObject("pack.alpha"))
                    ]),
                new RulesetCapabilityDiagnostic(
                    Code: "journal.timeline.invalid-range",
                    Message: "journal.timeline.invalid-range",
                    Severity: RulesetCapabilityDiagnosticSeverities.Error,
                    MessageKey: "journal.timeline.invalid-range",
                    MessageParameters:
                    [
                        new RulesetExplainParameter("subjectId", RulesetCapabilityBridge.FromObject("timeline-2")),
                        new RulesetExplainParameter("capabilityId", RulesetCapabilityBridge.FromObject("validate.choice"))
                    ]),
                new RulesetCapabilityDiagnostic(
                    Code: "journal.ledger.note-missing",
                    Message: "journal.ledger.note-missing",
                    Severity: RulesetCapabilityDiagnosticSeverities.Warning,
                    MessageKey: "journal.ledger.note-missing",
                    MessageParameters:
                    [
                        new RulesetExplainParameter("subjectId", RulesetCapabilityBridge.FromObject("ledger-2")),
                        new RulesetExplainParameter("providerId", RulesetCapabilityBridge.FromObject("provider.alpha")),
                        new RulesetExplainParameter("packId", RulesetCapabilityBridge.FromObject("pack.alpha"))
                    ])
            ],
            runtimeFingerprint: "sha256:runtime-1",
            explainHooksByCode: new Dictionary<string, ExplainHookReference>(StringComparer.Ordinal)
            {
                ["journal.ledger.note-missing"] = ledgerExplain,
                ["journal.timeline.ledger-missing"] = timelineExplain
            });

        AssertEx.SequenceEqual(
            composition.Attachments.Select(static entry => $"{entry.TargetKind}:{entry.TargetId}:{entry.Explain.HookId}"),
            [
                "ledger-entry:ledger-2:ledger-entry:ledger-2:trace-ledger-2",
                "timeline-event:timeline-2:timeline-event:timeline-2:trace-timeline-2"
            ],
            "Explain-hook composition should deduplicate and sort deterministic attachment keys.");
        AssertEx.Equal(
            ValidationSummaryStates.Invalid,
            summary.State,
            "Validation summaries should become invalid when at least one error diagnostic exists.");
        AssertEx.Equal(
            "validation.summary.invalid",
            ValidationSummaryLocalization.ResolveSummaryKey(summary),
            "Validation summaries should expose localization-safe summary keys.");
        AssertEx.SequenceEqual(
            summary.Failures.Select(static failure => failure.Code),
            ["journal.timeline.invalid-range", "journal.ledger.note-missing", "journal.timeline.ledger-missing"],
            "Validation summary failures should sort deterministically by severity then code.");
        AssertEx.True(
            summary.Failures.All(static failure => string.Equals(failure.RuntimeFingerprint, "sha256:runtime-1", StringComparison.Ordinal)),
            "Validation summary failures should carry normalized runtime fingerprint context.");
        AssertEx.True(
            string.Equals(summary.Failures[1].Explain?.HookId, "ledger-entry:ledger-2:trace-ledger-2", StringComparison.Ordinal)
            && string.Equals(summary.Failures[2].Explain?.HookId, "timeline-event:timeline-2:trace-timeline-2", StringComparison.Ordinal),
            "Validation summaries should attach explain-hook references for downstream integration surfaces.");
    }

    private static void ExplainValuePacketsStayDeterministicAndBounded()
    {
        DefaultExplainValuePacketService service = new();
        ExplainValuePacket packet = service.CreatePacket(new ExplainValuePacketInput(
            PacketId: " packet-1 ",
            CalculationKey: "initiative.total",
            RulesetId: RulesetDefaults.Sr5,
            RuntimeFingerprint: "sha256:golden-runtime",
            SubjectId: "runner-1",
            SubjectKind: CalculationReportSubjectKinds.DerivedValue,
            Value: RulesetCapabilityBridge.FromObject(14),
            ExplainTrace: CreateExplainTraceFixture(),
            Validation: new ValidationSummary(
                ScopeKind: " legality ",
                ScopeId: " runner-1 ",
                State: ValidationSummaryStates.Warnings,
                SummaryKey: "validation.summary.warnings",
                SummaryParameters: [],
                TotalCount: 1,
                ErrorCount: 0,
                WarningCount: 1,
                InfoCount: 0,
                Failures:
                [
                    new ValidationFailureEnvelope(
                        FailureId: " 0001:availability:runner-1 ",
                        Code: " availability ",
                        Severity: RulesetCapabilityDiagnosticSeverities.Warning,
                        MessageKey: "validation.warning.availability",
                        MessageParameters: [])
                ]),
            Delta: CreateRuntimeLockDiffFixture(),
            Counterfactuals:
            [
                CreateCounterfactualFixture("what-if-2", ExplainCounterfactualOutcomeKinds.WhatIf, 16, 2),
                CreateCounterfactualFixture("why-1", ExplainCounterfactualOutcomeKinds.Why, 14, 1),
                CreateCounterfactualFixture("why-not-0", ExplainCounterfactualOutcomeKinds.WhyNot, 12, 0),
                CreateCounterfactualFixture("trimmed", ExplainCounterfactualOutcomeKinds.WhatIf, 20, 3)
            ]));

        AssertEx.Equal("packet-1", packet.PacketId, "Explain value packets should normalize packet identifiers.");
        AssertEx.Equal(DefaultExplainValuePacketService.MaxCounterfactuals, packet.CounterfactualLimit, "Explain value packets should publish the bounded counterfactual limit.");
        AssertEx.Equal(1, packet.CounterfactualOverflowCount, "Explain value packets should report trimmed counterfactual overflow.");
        AssertEx.Equal(3, packet.Counterfactuals.Count, "Explain value packets should keep only the bounded counterfactual count.");
        AssertEx.Equal(1, packet.Validation?.WarningCount ?? 0, "Explain value packets should preserve warning posture.");
        AssertEx.True(packet.Delta?.Changes.Count > 0, "Explain value packets should retain before/after deltas.");
        AssertEx.SequenceEqual(
            [
                ExplainValuePacketCoverageKinds.BeforeAfterDelta,
                ExplainValuePacketCoverageKinds.BeforeAfterDelta,
                ExplainValuePacketCoverageKinds.BeforeAfterDelta,
                ExplainValuePacketCoverageKinds.BeforeAfterDelta,
                ExplainValuePacketCoverageKinds.Counterfactual,
                ExplainValuePacketCoverageKinds.Counterfactual,
                ExplainValuePacketCoverageKinds.Counterfactual,
                ExplainValuePacketCoverageKinds.LegalityState,
                ExplainValuePacketCoverageKinds.LegalityState,
                ExplainValuePacketCoverageKinds.LegalityState,
                ExplainValuePacketCoverageKinds.LegalityState,
                ExplainValuePacketCoverageKinds.MechanicalResult,
                ExplainValuePacketCoverageKinds.MechanicalResult,
                ExplainValuePacketCoverageKinds.MechanicalResult,
                ExplainValuePacketCoverageKinds.MechanicalResult,
                ExplainValuePacketCoverageKinds.SourceAnchor,
                ExplainValuePacketCoverageKinds.SourceAnchor,
                ExplainValuePacketCoverageKinds.SourceAnchor,
                ExplainValuePacketCoverageKinds.SourceAnchor,
                ExplainValuePacketCoverageKinds.Warning,
                ExplainValuePacketCoverageKinds.Warning,
                ExplainValuePacketCoverageKinds.Warning,
                ExplainValuePacketCoverageKinds.Warning
            ],
            packet.CoverageRegistry.Select(static row => row.SurfaceKind),
            "Explain value packets should emit ordered coverage rows for promoted visible-value surfaces.");
        AssertEx.SequenceEqual(
            ["why-not-0", "why-1", "what-if-2"],
            packet.Counterfactuals.Select(static counterfactual => counterfactual.CounterfactualId),
            "Explain value packets should order counterfactual packets deterministically.");
        AssertEx.True(
            packet.SourceAnchors.Any(static pointer => string.Equals(pointer.Kind, RulesetEvidencePointerKinds.RuntimeLock, StringComparison.Ordinal)),
            "Explain value packets should preserve runtime and source-anchor evidence.");
        AssertEx.True(
            packet.CoverageRegistry.Any(static row =>
                string.Equals(row.SurfaceKind, ExplainValuePacketCoverageKinds.MechanicalResult, StringComparison.Ordinal)
                && string.Equals(row.SubjectId, "why-not-0", StringComparison.Ordinal)),
            "Explain value packets should emit coverage rows for each counterfactual visible result.");
        AssertEx.True(
            packet.CoverageRegistry.Any(static row =>
                string.Equals(row.SurfaceKind, ExplainValuePacketCoverageKinds.LegalityState, StringComparison.Ordinal)
                && string.Equals(row.SubjectId, "why-1", StringComparison.Ordinal)
                && row.SummaryParameters.Any(static parameter => string.Equals(parameter.Name, "state", StringComparison.Ordinal))),
            "Explain value packets should emit legality-state coverage for counterfactual rows.");
        AssertEx.True(
            packet.CoverageRegistry.Any(static row =>
                string.Equals(row.SurfaceKind, ExplainValuePacketCoverageKinds.SourceAnchor, StringComparison.Ordinal)
                && string.Equals(row.SubjectId, "what-if-2:anchors", StringComparison.Ordinal)),
            "Explain value packets should emit source-anchor coverage for counterfactual rows.");
        AssertEx.True(
            packet.CoverageRegistry.Any(static row =>
                string.Equals(row.SurfaceKind, ExplainValuePacketCoverageKinds.Warning, StringComparison.Ordinal)
                && string.Equals(row.SubjectId, "why-not-0", StringComparison.Ordinal)),
            "Explain value packets should emit warning coverage for counterfactual rows.");
        AssertEx.True(
            packet.Counterfactuals.All(static counterfactual =>
                string.Equals(counterfactual.OutcomeKind, ExplainCounterfactualOutcomeKinds.Why, StringComparison.Ordinal)
                || string.Equals(counterfactual.OutcomeKind, ExplainCounterfactualOutcomeKinds.WhyNot, StringComparison.Ordinal)
                || string.Equals(counterfactual.OutcomeKind, ExplainCounterfactualOutcomeKinds.WhatIf, StringComparison.Ordinal)),
            "Explain value packets should keep counterfactual outcomes inside the promoted packet surface.");
        AssertEx.True(
            !packet.CoverageRegistry.Any(static row => string.Equals(row.SubjectId, "trimmed", StringComparison.Ordinal)),
            "Explain value packets should not leak trimmed counterfactuals into the coverage registry.");
        bool rejectedUnsupportedOutcomeKind = false;
        try
        {
            service.CreatePacket(new ExplainValuePacketInput(
                PacketId: "packet-invalid",
                CalculationKey: "initiative.total",
                RulesetId: RulesetDefaults.Sr5,
                RuntimeFingerprint: "sha256:golden-runtime",
                SubjectId: "runner-1",
                SubjectKind: CalculationReportSubjectKinds.DerivedValue,
                Value: RulesetCapabilityBridge.FromObject(14),
                ExplainTrace: CreateExplainTraceFixture(),
                Counterfactuals:
                [
                    CreateCounterfactualFixture("unsupported-outcome", "because", 9, 0)
                ]));
        }
        catch (ArgumentOutOfRangeException)
        {
            rejectedUnsupportedOutcomeKind = true;
        }

        AssertEx.True(
            rejectedUnsupportedOutcomeKind,
            "Explain value packets should reject unsupported counterfactual outcome kinds instead of publishing ad hoc packet posture.");

        ServiceProvider serviceProvider = new ServiceCollection()
            .AddChummerHeadlessCore(AppContext.BaseDirectory, Directory.GetCurrentDirectory())
            .BuildServiceProvider();
        IExplainValuePacketService registeredService = serviceProvider.GetRequiredService<IExplainValuePacketService>();
        AssertEx.Equal(
            typeof(DefaultExplainValuePacketService),
            registeredService.GetType(),
            "Explain value packets should stay available through the core headless dependency graph.");
    }

    private static void ContentInstallPreviewsEmitLocalizationKeys()
    {
        RuleProfileApplyTarget sessionLedgerTarget = new(RuleProfileApplyTargetKinds.SessionLedger, "session-1");
        RuleProfileApplyTarget workspaceTarget = new(RuleProfileApplyTargetKinds.Workspace, "workspace-1");

        RuntimeLockRegistryEntry runtimeLockEntry = new(
            LockId: "runtime-lock-1",
            Owner: OwnerScope.LocalSingleUser,
            Title: "Seattle Runtime",
            Visibility: ArtifactVisibilityModes.LocalOnly,
            CatalogKind: RuntimeLockCatalogKinds.Saved,
            RuntimeLock: new ResolvedRuntimeLock(
                RulesetId: RulesetDefaults.Sr5,
                ContentBundles:
                [
                    new ContentBundleDescriptor(
                        BundleId: "official.sr5.base",
                        RulesetId: RulesetDefaults.Sr5,
                        Version: "schema-1",
                        Title: "SR5 Base",
                        Description: "Built-in base content.",
                        AssetPaths: ["data/", "lang/"])
                ],
                RulePacks: [],
                ProviderBindings: new Dictionary<string, string>(StringComparer.Ordinal),
                EngineApiVersion: "rulepack-v1",
                RuntimeFingerprint: "sha256:runtime-lock-1"),
            UpdatedAtUtc: DateTimeOffset.UnixEpoch.AddHours(1),
            Description: "Pinned local runtime.",
            Install: new ArtifactInstallState(ArtifactInstallStates.Available));
        DefaultRuntimeLockInstallService runtimeLockService = new(
            new RuntimeLockRegistryServiceStub([runtimeLockEntry]),
            new RuntimeLockInstallHistoryStoreStub());
        RuntimeLockInstallPreviewReceipt? runtimeLockPreview = runtimeLockService.Preview(
            OwnerScope.LocalSingleUser,
            runtimeLockEntry.LockId,
            sessionLedgerTarget,
            RulesetDefaults.Sr5);

        AssertEx.NotNull(runtimeLockPreview, "Runtime-lock preview should resolve the seeded entry.");
        AssertEx.SequenceEqual(
            runtimeLockPreview!.Changes.Select(change => change.SummaryKey ?? string.Empty),
            [
                "runtime.lock.install.preview.runtime-lock-pinned",
                "runtime.lock.install.preview.session-replay-required"
            ],
            "Runtime-lock install previews should expose deterministic keyed summaries.");
        AssertEx.SequenceEqual(
            runtimeLockPreview.Warnings.Select(warning => warning.MessageKey ?? string.Empty),
            [
                "runtime.lock.install.warning.builtin-only",
                "runtime.lock.install.warning.local-only"
            ],
            "Runtime-lock install previews should expose deterministic keyed warnings.");
        AssertEx.True(
            runtimeLockPreview.Changes.All(change =>
                string.Equals(change.Summary, change.SummaryKey, StringComparison.Ordinal)
                && change.SummaryParameters is { Count: > 0 }),
            "Runtime-lock install previews should keep summary payloads localization-ready.");
        AssertEx.True(
            runtimeLockPreview.Warnings.All(warning =>
                string.Equals(warning.Message, warning.MessageKey, StringComparison.Ordinal)
                && warning.MessageParameters is { Count: > 0 }),
            "Runtime-lock install warnings should keep message payloads localization-ready.");

        RulePackRegistryEntry reviewPackEntry = CreateRulePackEntry(
            packId: "review-pack",
            capabilities:
            [
                new RulePackCapabilityDescriptor(
                    RulePackCapabilityIds.ValidateCharacter,
                    RulePackAssetKinds.Lua,
                    RulePackAssetModes.AddProvider,
                    Explainable: true,
                    SessionSafe: false)
            ]);
        RulePackRegistryEntry contentOnlyPackEntry = CreateRulePackEntry(
            packId: "content-only-pack",
            capabilities: []);
        DefaultRulePackInstallService rulePackService = new(
            new RulePackRegistryServiceStub([reviewPackEntry, contentOnlyPackEntry]),
            new RulePackInstallStateStoreStub(),
            new RulePackInstallHistoryStoreStub());
        RulePackInstallPreviewReceipt? reviewPackPreview = rulePackService.Preview(
            OwnerScope.LocalSingleUser,
            "review-pack",
            sessionLedgerTarget,
            RulesetDefaults.Sr5);
        RulePackInstallPreviewReceipt? contentOnlyPackPreview = rulePackService.Preview(
            OwnerScope.LocalSingleUser,
            "content-only-pack",
            workspaceTarget,
            RulesetDefaults.Sr5);

        AssertEx.NotNull(reviewPackPreview, "RulePack preview should resolve the seeded review-required pack.");
        AssertEx.NotNull(contentOnlyPackPreview, "RulePack preview should resolve the seeded content-only pack.");
        AssertEx.SequenceEqual(
            reviewPackPreview!.Changes.Select(change => change.SummaryKey ?? string.Empty),
            [
                "rulepack.install.preview.install-state-changed",
                "rulepack.install.preview.runtime-review-required",
                "rulepack.install.preview.session-replay-required"
            ],
            "RulePack install previews should expose deterministic keyed summaries.");
        AssertEx.SequenceEqual(
            reviewPackPreview.Warnings.Select(warning => warning.MessageKey ?? string.Empty),
            ["rulepack.install.warning.local-only"],
            "RulePack install previews should preserve keyed local-only warnings.");
        AssertEx.Equal(
            "rulepack.install.warning.content-only",
            contentOnlyPackPreview!.Warnings[1].MessageKey,
            "Content-only RulePacks should emit keyed content-only warnings.");
        AssertEx.True(
            reviewPackPreview.Changes.All(change =>
                string.Equals(change.Summary, change.SummaryKey, StringComparison.Ordinal)
                && change.SummaryParameters is { Count: > 0 }),
            "RulePack install previews should keep summary payloads localization-ready.");

        DefaultRuleProfileApplicationService ruleProfileService = new(
            new RuleProfileRegistryServiceStub([CreateProfile(), CreateBuiltinOnlyProfile()]),
            new RuntimeLockInstallServiceStub(),
            new RuleProfileInstallStateStoreStub(),
            new RuleProfileInstallHistoryStoreStub());
        RuleProfilePreviewReceipt? profilePreview = ruleProfileService.Preview(
            OwnerScope.LocalSingleUser,
            "official.sr5.core",
            sessionLedgerTarget,
            RulesetDefaults.Sr5);
        RuleProfilePreviewReceipt? builtinProfilePreview = ruleProfileService.Preview(
            OwnerScope.LocalSingleUser,
            "official.sr5.base-only",
            workspaceTarget,
            RulesetDefaults.Sr5);

        AssertEx.NotNull(profilePreview, "RuleProfile preview should resolve the seeded profile.");
        AssertEx.NotNull(builtinProfilePreview, "RuleProfile preview should resolve the built-in-only profile.");
        AssertEx.SequenceEqual(
            profilePreview!.Changes.Select(change => change.SummaryKey ?? string.Empty),
            [
                "ruleprofile.preview.runtime-lock-pinned",
                "ruleprofile.preview.rulepack-selection-changed",
                "ruleprofile.preview.session-replay-required"
            ],
            "RuleProfile previews should expose deterministic keyed summaries.");
        AssertEx.SequenceEqual(
            profilePreview.Warnings.Select(warning => warning.MessageKey ?? string.Empty),
            ["ruleprofile.preview.warning.local-only"],
            "RuleProfile previews should preserve keyed local-only warnings.");
        AssertEx.Equal(
            "ruleprofile.preview.warning.builtin-only",
            builtinProfilePreview!.Warnings[1].MessageKey,
            "Built-in-only RuleProfiles should emit keyed built-in runtime warnings.");
        AssertEx.True(
            profilePreview.Changes.All(change =>
                string.Equals(change.Summary, change.SummaryKey, StringComparison.Ordinal)
                && change.SummaryParameters is { Count: > 0 }),
            "RuleProfile previews should keep summary payloads localization-ready.");
    }

    private static void NpcVaultRegistryEmitsCuratedPackets()
    {
        DefaultNpcVaultRegistryService service = new();

        IReadOnlyList<NpcEntryRegistryEntry> sr5Entries = service.ListEntries(OwnerScope.LocalSingleUser, RulesetDefaults.Sr5);
        IReadOnlyList<NpcPackRegistryEntry> sr5Packs = service.ListPacks(OwnerScope.LocalSingleUser, RulesetDefaults.Sr5);
        IReadOnlyList<EncounterPackRegistryEntry> sr5Encounters = service.ListEncounterPacks(OwnerScope.LocalSingleUser, RulesetDefaults.Sr5);
        IReadOnlyList<NpcEntryRegistryEntry> sr6Entries = service.ListEntries(OwnerScope.LocalSingleUser, RulesetDefaults.Sr6);
        EncounterPackRegistryEntry? sr5Checkpoint = service.GetEncounterPack(OwnerScope.LocalSingleUser, "renraku-checkpoint", RulesetDefaults.Sr5);

        AssertEx.True(
            sr5Entries.Count >= 2
            && sr5Entries.Any(entry => string.Equals(entry.Manifest.EntryId, "red-samurai", StringComparison.Ordinal))
            && sr5Entries.Any(entry => string.Equals(entry.Manifest.EntryId, "renraku-spider", StringComparison.Ordinal)),
            "Default NPC vault should expose curated SR5 entry packets.");
        AssertEx.True(
            sr5Packs.Any(pack => string.Equals(pack.Manifest.PackId, "renraku-security", StringComparison.Ordinal)),
            "Default NPC vault should expose a curated SR5 GM pack.");
        AssertEx.True(
            sr5Encounters.Any(pack => string.Equals(pack.Manifest.EncounterPackId, "renraku-checkpoint", StringComparison.Ordinal)),
            "Default NPC vault should expose a curated SR5 encounter packet.");
        AssertEx.True(
            sr6Entries.Count >= 2
            && sr6Entries.Any(entry => string.Equals(entry.Manifest.EntryId, "neon-razor-biker", StringComparison.Ordinal))
            && sr6Entries.Any(entry => string.Equals(entry.Manifest.EntryId, "hex-lantern-mage", StringComparison.Ordinal)),
            "Default NPC vault should expose curated SR6 preview packets.");
        AssertEx.NotNull(sr5Checkpoint, "Curated SR5 encounter packet should resolve by id.");
        AssertEx.True(
            sr5Checkpoint!.Manifest.Participants.Any(reference =>
                string.Equals(reference.EntryId, "renraku-spider", StringComparison.Ordinal)
                && string.Equals(reference.Role, "matrix-support", StringComparison.Ordinal)),
            "Curated SR5 encounter packets should preserve role-bound GM prep participants.");
    }

    private static void HubCatalogSurfacesNpcVaultPackets()
    {
        DefaultHubCatalogService service = new(
            new RulesetPluginRegistry([new Sr5RulesetPlugin(), new Sr6RulesetPlugin()]),
            new RulePackInstallHistoryStoreStub(),
            new RulePackRegistryServiceStub([]),
            new RuleProfileInstallHistoryStoreStub(),
            new RuleProfileRegistryServiceStub([]),
            new BuildKitRegistryServiceStub([]),
            new EmptyHubReviewService(),
            new EmptyHubPublisherStore(),
            new DefaultNpcVaultRegistryService(),
            new RuntimeLockInstallHistoryStoreStub(),
            new RuntimeLockRegistryServiceStub([]));

        HubCatalogResultPage page = service.Search(
            OwnerScope.LocalSingleUser,
            new BrowseQuery(
                QueryText: "Renraku",
                FacetSelections: new Dictionary<string, IReadOnlyList<string>>(),
                SortId: HubCatalogSortIds.Title));
        HubProjectDetailProjection? encounterPack = service.GetProjectDetail(
            OwnerScope.LocalSingleUser,
            HubCatalogItemKinds.EncounterPack,
            "renraku-checkpoint",
            RulesetDefaults.Sr5);

        AssertEx.True(
            page.Items.Any(item => item.Kind == HubCatalogItemKinds.NpcEntry && string.Equals(item.ItemId, "red-samurai", StringComparison.Ordinal)),
            "Hub catalog search should surface built-in NPC entry packets.");
        AssertEx.True(
            page.Items.Any(item => item.Kind == HubCatalogItemKinds.NpcPack && string.Equals(item.ItemId, "renraku-security", StringComparison.Ordinal)),
            "Hub catalog search should surface built-in NPC packs.");
        AssertEx.NotNull(encounterPack, "Hub catalog detail should resolve built-in encounter packets.");
        AssertEx.True(
            encounterPack!.Dependencies.Any(dependency =>
                string.Equals(dependency.ItemId, "renraku-spider", StringComparison.Ordinal)
                && string.Equals(dependency.Notes, "matrix-support", StringComparison.Ordinal)),
            "Hub catalog detail should preserve built-in encounter participant roles.");
        AssertEx.True(
            encounterPack.Facts.Any(fact =>
                string.Equals(fact.FactId, "gm-board-ready", StringComparison.Ordinal)
                && string.Equals(fact.Value, "true", StringComparison.Ordinal)),
            "Hub catalog detail should surface GM-board readiness for built-in encounter packets.");
    }

    private static void RelationshipHeatSimulationStaysDeterministic()
    {
        DefaultRelationshipHeatService service = new();

        HeatComputationResult heat = service.ComputeHeat(new HeatComputationInput(
            MatrixHeat: 12m,
            LawEnforcementHeat: 9m,
            CorpAttention: 8m,
            MagicalAttention: 6m,
            DistrictAlertness: 5m));
        PublicAwarenessComputationResult awareness = service.ComputePublicAwareness(new PublicAwarenessComputationInput(
            Notoriety: 6m,
            StreetCred: 2m,
            ExistingPublicAwareness: 10m));
        FavorDebtComputationResult debt = service.ComputeFavorDebt(new FavorDebtComputationInput(
            ExistingDebt: 4m,
            FavorValue: 3m,
            IsRepayment: false));
        FavorDebtComputationResult repayment = service.ComputeFavorDebt(new FavorDebtComputationInput(
            ExistingDebt: debt.UpdatedDebt,
            FavorValue: 2m,
            IsRepayment: true));
        FactionResponseSeed faction = service.ComputeFactionResponseSeed(
            factionId: "redmond-watch",
            hostility: 24m,
            exposure: 32m);

        AssertEx.Equal(40m, heat.CompositeHeat, "Relationship heat should sum the governed attention channels.");
        AssertEx.Equal("heat.high", heat.ThresholdKey, "Relationship heat should resolve the deterministic threshold band.");
        AssertEx.Equal(12.5m, awareness.PublicAwareness, "Public awareness should compose notoriety, street cred, and existing awareness deterministically.");
        AssertEx.Equal(2.5m, awareness.Delta, "Public awareness should emit the deterministic delta from the existing baseline.");
        AssertEx.Equal(7m, debt.UpdatedDebt, "Favor debt should increase by the normalized request value.");
        AssertEx.Equal(5m, repayment.UpdatedDebt, "Favor debt repayment should lower the governed debt without dropping below zero.");
        AssertEx.Equal("redmond-watch", faction.FactionId, "Faction response seeds should preserve faction ids.");
        AssertEx.Equal(48m, faction.ResponseScore, "Faction response seeds should combine hostility and exposure deterministically.");
        AssertEx.SequenceEqual(faction.ResponseTags, ["faction.response.high"], "Faction response seeds should emit the deterministic response tag.");
    }

    private static void CampaignAdvanceReceiptsStayDeterministic()
    {
        DefaultCampaignAdvanceReceiptService service = new(
            new DefaultRelationshipHeatService(),
            new DefaultSemanticSeedService(new DefaultAestheticDigestService()));

        CampaignAdvanceReceiptBundle receipt = service.Build(new CampaignAdvanceReceiptInput(
            CampaignId: "campaign-7",
            RunnerId: "runner-1",
            RulesetId: RulesetDefaults.Sr5,
            Adoption: new CampaignAdoptionInput(
                CampaignId: "campaign-7",
                RulesetId: RulesetDefaults.Sr5,
                AdoptedRunnerIds: ["runner-1", "runner-2"],
                MissingRunnerIds: [],
                ConflictTags: [],
                CrewContextTags: ["street", "trust"]),
            Reward: new RewardEventInput(
                RewardEventId: "reward-2048",
                RewardKind: "karma",
                Amount: 6m,
                Unit: "karma",
                GoalProgressDelta: 1.5m,
                RewardTags: ["primary-objective", "session-closeout"]),
            Downtime: new DowntimeAllocationInput(
                Days: 3,
                RecoveryRatePerDay: 2m,
                InitialBurden: 9m,
                ActivityTags: ["healing", "legwork"]),
            Goal: new RunnerGoalUpdateInput(
                GoalId: "goal-7",
                GoalTitle: "Clear the bounty",
                CurrentProgress: 2m,
                TargetProgress: 10m,
                RewardProgressDelta: 1.5m,
                DowntimeProgressDelta: 0.5m,
                GoalTags: ["heat", "survival"]),
            Consequence: new BlackLedgerConsequenceInput(
                ResolutionReportId: "rr-2048",
                RunId: "run-2048",
                FeedId: "shadowfeed-2048",
                FactionId: "redmond-watch",
                Hostility: 24m,
                Exposure: 32m,
                ConsequenceTags: ["intel", "security"],
                SpoilerTags: [])));

        AssertEx.Equal(CampaignAdoptionConfidencePostures.Governed, receipt.Adoption.Posture, "Campaign adoption should stay governed when mappings are complete.");
        AssertEx.Equal(6m, receipt.Downtime.RecoveredBurden, "Downtime receipts should preserve deterministic burden recovery.");
        AssertEx.Equal(RunnerGoalUpdateStates.Advanced, receipt.Goal.State, "Runner goals should advance when reward and downtime progress are both present.");
        AssertEx.Equal(4m, receipt.Goal.UpdatedProgress, "Runner goal receipts should clamp to the deterministic updated progress.");
        AssertEx.Equal(BlackLedgerConsequencePostures.Governed, receipt.Consequence.Posture, "BLACK LEDGER receipts should stay governed when adoption and spoiler posture are clean.");
        AssertEx.Equal(48m, receipt.Consequence.ResponseScore, "BLACK LEDGER receipts should preserve faction response scoring.");
        AssertEx.SequenceEqual(
            ["heat.high", "heat.low", "heat.medium", "intel", "security"],
            receipt.Consequence.ConsequenceTags,
            "BLACK LEDGER receipts should merge run-summary consequence tags with explicit consequence tags deterministically.");
        AssertEx.Equal("family:campaign_adoption_runner_goal_and_black_ledger", receipt.DeterministicReceipt.ParityFamilyId, "Campaign-advance deterministic receipts should stay pinned to the campaign-adoption parity family.");
        AssertEx.Equal("world-tick:campaign-7:rr-2048", receipt.DeterministicReceipt.WorldTickId, "Campaign-advance deterministic receipts should preserve the world-tick id.");
        AssertEx.Equal("news-item:shadowfeed-2048:rr-2048", receipt.DeterministicReceipt.NewsItemId, "Campaign-advance deterministic receipts should preserve the player-safe news item id.");
    }

    private static void CampaignAdvanceReceiptsDowngradeWhenAdoptionOrSpoilerStateDrifts()
    {
        DefaultCampaignAdvanceReceiptService service = new(
            new DefaultRelationshipHeatService(),
            new DefaultSemanticSeedService(new DefaultAestheticDigestService()));

        CampaignAdvanceReceiptBundle receipt = service.Build(new CampaignAdvanceReceiptInput(
            CampaignId: "campaign-7",
            RunnerId: "runner-1",
            RulesetId: RulesetDefaults.Sr5,
            Adoption: new CampaignAdoptionInput(
                CampaignId: "campaign-7",
                RulesetId: RulesetDefaults.Sr5,
                AdoptedRunnerIds: ["runner-1"],
                MissingRunnerIds: ["runner-2"],
                ConflictTags: ["duplicate-contact-map"]),
            Reward: new RewardEventInput(
                RewardEventId: "reward-2048",
                RewardKind: "karma",
                Amount: 6m,
                Unit: "karma",
                GoalProgressDelta: 1.5m),
            Downtime: new DowntimeAllocationInput(
                Days: 3,
                RecoveryRatePerDay: 2m,
                InitialBurden: 9m),
            Goal: new RunnerGoalUpdateInput(
                GoalId: "goal-7",
                GoalTitle: "Clear the bounty",
                CurrentProgress: 2m,
                TargetProgress: 10m,
                RewardProgressDelta: 1.5m,
                DowntimeProgressDelta: 0.5m),
            Consequence: new BlackLedgerConsequenceInput(
                ResolutionReportId: "rr-2048",
                RunId: "run-2048",
                FeedId: "shadowfeed-2048",
                FactionId: "redmond-watch",
                Hostility: 24m,
                Exposure: 32m,
                ConsequenceTags: ["intel"],
                SpoilerTags: ["betrayal"])));

        AssertEx.Equal(CampaignAdoptionConfidencePostures.Blocked, receipt.Adoption.Posture, "Missing runner mappings should block adoption receipts.");
        AssertEx.Equal(BlackLedgerConsequencePostures.Blocked, receipt.Consequence.Posture, "Blocked adoption should block BLACK LEDGER publication receipts.");
        AssertEx.Equal(BlackLedgerConsequenceAudiences.GmOnly, receipt.Consequence.Audience, "Spoiler-tagged consequences should stay GM-only.");
        AssertEx.SequenceEqual(receipt.Consequence.SpoilerTags, ["betrayal"], "Spoiler tags should survive deterministic sorting.");
    }

    private static void CampaignAdvanceReceiptsStayReviewRequiredWhenConflictsRemain()
    {
        DefaultCampaignAdvanceReceiptService service = new(
            new DefaultRelationshipHeatService(),
            new DefaultSemanticSeedService(new DefaultAestheticDigestService()));

        CampaignAdvanceReceiptBundle receipt = service.Build(new CampaignAdvanceReceiptInput(
            CampaignId: "campaign-7",
            RunnerId: "runner-1",
            RulesetId: RulesetDefaults.Sr5,
            Adoption: new CampaignAdoptionInput(
                CampaignId: "campaign-7",
                RulesetId: RulesetDefaults.Sr5,
                AdoptedRunnerIds: ["runner-1", "runner-2"],
                MissingRunnerIds: [],
                ConflictTags: ["duplicate-contact-map", "roster-ambiguity"]),
            Reward: new RewardEventInput(
                RewardEventId: "reward-2048",
                RewardKind: "karma",
                Amount: 6m,
                Unit: "karma",
                GoalProgressDelta: 1.5m),
            Downtime: new DowntimeAllocationInput(
                Days: 3,
                RecoveryRatePerDay: 2m,
                InitialBurden: 9m),
            Goal: new RunnerGoalUpdateInput(
                GoalId: "goal-7",
                GoalTitle: "Clear the bounty",
                CurrentProgress: 2m,
                TargetProgress: 10m,
                RewardProgressDelta: 1.5m,
                DowntimeProgressDelta: 0.5m),
            Consequence: new BlackLedgerConsequenceInput(
                ResolutionReportId: "rr-2048",
                RunId: "run-2048",
                FeedId: "shadowfeed-2048",
                FactionId: "redmond-watch",
                Hostility: 24m,
                Exposure: 32m,
                ConsequenceTags: ["intel"],
                SpoilerTags: [])));

        AssertEx.Equal(CampaignAdoptionConfidencePostures.ReviewRequired, receipt.Adoption.Posture, "Conflict-bearing adoption should remain review-required when all runners still map.");
        AssertEx.SequenceEqual(receipt.Adoption.ConflictTags, ["duplicate-contact-map", "roster-ambiguity"], "Review-required adoption should preserve deterministic conflict tags.");
        AssertEx.Equal(BlackLedgerConsequencePostures.ReviewRequired, receipt.Consequence.Posture, "Conflict-bearing adoption should keep BLACK LEDGER publication review-required.");
        AssertEx.Equal(BlackLedgerConsequenceAudiences.PlayerSafe, receipt.Consequence.Audience, "Conflict-only drift should remain player-safe without spoiler tags.");
        AssertEx.Equal("review-required", receipt.DeterministicReceipt.AdoptionPosture, "Review-required adoption should flow into the deterministic campaign-advance receipt.");
        AssertEx.Equal("review-required", receipt.DeterministicReceipt.ConsequencePosture, "Review-required adoption should keep downstream BLACK LEDGER publication review-required.");
    }

    private static void CampaignAdvanceReceiptsMarkGoalAchievedWhenRewardAndDowntimeFinishProgress()
    {
        DefaultCampaignAdvanceReceiptService service = new(
            new DefaultRelationshipHeatService(),
            new DefaultSemanticSeedService(new DefaultAestheticDigestService()));

        CampaignAdvanceReceiptBundle receipt = service.Build(new CampaignAdvanceReceiptInput(
            CampaignId: "campaign-7",
            RunnerId: "runner-1",
            RulesetId: RulesetDefaults.Sr5,
            Adoption: new CampaignAdoptionInput(
                CampaignId: "campaign-7",
                RulesetId: RulesetDefaults.Sr5,
                AdoptedRunnerIds: ["runner-1", "runner-2"],
                MissingRunnerIds: [],
                ConflictTags: []),
            Reward: new RewardEventInput(
                RewardEventId: "reward-2048",
                RewardKind: "karma",
                Amount: 6m,
                Unit: "karma",
                GoalProgressDelta: 0.5m),
            Downtime: new DowntimeAllocationInput(
                Days: 3,
                RecoveryRatePerDay: 2m,
                InitialBurden: 9m),
            Goal: new RunnerGoalUpdateInput(
                GoalId: "goal-7",
                GoalTitle: "Clear the bounty",
                CurrentProgress: 4m,
                TargetProgress: 5m,
                RewardProgressDelta: 0.5m,
                DowntimeProgressDelta: 1m,
                GoalTags: ["heat", "survival"]),
            Consequence: new BlackLedgerConsequenceInput(
                ResolutionReportId: "rr-2048",
                RunId: "run-2048",
                FeedId: "shadowfeed-2048",
                FactionId: "redmond-watch",
                Hostility: 24m,
                Exposure: 32m,
                ConsequenceTags: ["intel"],
                SpoilerTags: [])));

        AssertEx.Equal(RunnerGoalUpdateStates.Achieved, receipt.Goal.State, "Reward plus downtime progress should mark the runner goal achieved.");
        AssertEx.Equal(5m, receipt.Goal.UpdatedProgress, "Achieved goals should clamp to the target progress.");
        AssertEx.Equal(1.5m, receipt.Goal.AppliedProgressDelta, "Achieved goals should preserve the combined reward and downtime delta.");
        AssertEx.SequenceEqual(receipt.Goal.GoalTags, ["heat", "survival"], "Achieved goals should preserve deterministic goal tags.");
    }

    private static RuleProfileRegistryEntry CreateProfile()
    {
        return new RuleProfileRegistryEntry(
            new RuleProfileManifest(
                ProfileId: "official.sr5.core",
                Title: "Official SR5 Core",
                Description: "Curated runtime.",
                RulesetId: RulesetDefaults.Sr5,
                Audience: RuleProfileAudienceKinds.General,
                CatalogKind: RuleProfileCatalogKinds.Official,
                RulePacks:
                [
                    new RuleProfilePackSelection(
                        new ArtifactVersionReference("house-rules", "1.0.0"),
                        Required: true,
                        EnabledByDefault: true)
                ],
                DefaultToggles: [],
                RuntimeLock: new ResolvedRuntimeLock(
                    RulesetId: RulesetDefaults.Sr5,
                    ContentBundles:
                    [
                        new ContentBundleDescriptor(
                            BundleId: "official.sr5.base",
                            RulesetId: RulesetDefaults.Sr5,
                            Version: "schema-1",
                            Title: "SR5 Base",
                            Description: "Built-in base content.",
                            AssetPaths: ["data/", "lang/"])
                    ],
                    RulePacks: [new ArtifactVersionReference("house-rules", "1.0.0")],
                    ProviderBindings: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [RulePackCapabilityIds.ContentCatalog] = "house-rules/content.catalog"
                    },
                    EngineApiVersion: "rulepack-v1",
                    RuntimeFingerprint: "runtime-lock-sha256"),
                UpdateChannel: RuleProfileUpdateChannels.Stable),
            new RuleProfilePublicationMetadata(
                OwnerId: "local-single-user",
                Visibility: ArtifactVisibilityModes.LocalOnly,
                PublicationStatus: RulePackPublicationStatuses.Published,
                Review: new RulePackReviewDecision(RulePackReviewStates.NotRequired),
                Shares: []),
            new ArtifactInstallState(ArtifactInstallStates.Available),
            RegistryEntrySourceKinds.BuiltInCoreProfile);
    }

    private static RuleProfileRegistryEntry CreateBuiltinOnlyProfile()
    {
        return new RuleProfileRegistryEntry(
            new RuleProfileManifest(
                ProfileId: "official.sr5.base-only",
                Title: "Official SR5 Base Only",
                Description: "Base runtime without pack overlays.",
                RulesetId: RulesetDefaults.Sr5,
                Audience: RuleProfileAudienceKinds.General,
                CatalogKind: RuleProfileCatalogKinds.Official,
                RulePacks: [],
                DefaultToggles: [],
                RuntimeLock: new ResolvedRuntimeLock(
                    RulesetId: RulesetDefaults.Sr5,
                    ContentBundles:
                    [
                        new ContentBundleDescriptor(
                            BundleId: "official.sr5.base",
                            RulesetId: RulesetDefaults.Sr5,
                            Version: "schema-1",
                            Title: "SR5 Base",
                            Description: "Built-in base content.",
                            AssetPaths: ["data/", "lang/"])
                    ],
                    RulePacks: [],
                    ProviderBindings: new Dictionary<string, string>(StringComparer.Ordinal),
                    EngineApiVersion: "rulepack-v1",
                    RuntimeFingerprint: "runtime-lock-sha256-base-only"),
                UpdateChannel: RuleProfileUpdateChannels.Stable),
            new RuleProfilePublicationMetadata(
                OwnerId: "local-single-user",
                Visibility: ArtifactVisibilityModes.LocalOnly,
                PublicationStatus: RulePackPublicationStatuses.Published,
                Review: new RulePackReviewDecision(RulePackReviewStates.NotRequired),
                Shares: []),
            new ArtifactInstallState(ArtifactInstallStates.Available),
            RegistryEntrySourceKinds.BuiltInCoreProfile);
    }

    private static DefaultRuleEnvironmentStudioService CreateRuleEnvironmentStudioService(
        RuleProfileRegistryEntry profile,
        IReadOnlyList<RuntimeLockRegistryEntry> runtimes)
    {
        RuleProfileRegistryServiceStub profileRegistry = new([profile]);
        RulePackRegistryServiceStub packRegistry = new(
        [
            CreateRulePackEntry(
                packId: "house-rules",
                capabilities:
                [
                    new RulePackCapabilityDescriptor(
                        RulePackCapabilityIds.ContentCatalog,
                        "json",
                        "merge-catalog",
                        Explainable: true,
                        SessionSafe: true)
                ])
        ]);
        DefaultRuleProfileApplicationService profileApplicationService = new(
            profileRegistry,
            new RuntimeLockInstallServiceStub(),
            new RuleProfileInstallStateStoreStub(),
            new RuleProfileInstallHistoryStoreStub());
        DefaultRuntimeInspectorService runtimeInspectorService = new(
            new RulesetPluginRegistry([new Sr5RulesetPlugin()]),
            profileRegistry,
            packRegistry);

        return new DefaultRuleEnvironmentStudioService(
            profileApplicationService,
            runtimeInspectorService,
            new DefaultRuntimeLockDiffService(),
            new RuntimeLockRegistryServiceStub(runtimes));
    }

    private static RuleProfileRegistryEntry CreateDeterministicInspectorProfile(
        string profileId,
        IReadOnlyList<RuleProfilePackSelection> rulePacks,
        IReadOnlyDictionary<string, string> providerBindings)
    {
        return new RuleProfileRegistryEntry(
            new RuleProfileManifest(
                ProfileId: profileId,
                Title: $"{profileId} Title",
                Description: "Deterministic runtime inspector profile.",
                RulesetId: RulesetDefaults.Sr5,
                Audience: RuleProfileAudienceKinds.General,
                CatalogKind: RuleProfileCatalogKinds.Official,
                RulePacks: rulePacks,
                DefaultToggles: [],
                RuntimeLock: new ResolvedRuntimeLock(
                    RulesetId: RulesetDefaults.Sr5,
                    ContentBundles:
                    [
                        new ContentBundleDescriptor(
                            BundleId: "official.sr5.base",
                            RulesetId: RulesetDefaults.Sr5,
                            Version: "schema-1",
                            Title: "SR5 Base",
                            Description: "Built-in base content.",
                            AssetPaths: ["lang/", "data/"])
                    ],
                    RulePacks: rulePacks.Select(static pack => pack.RulePack).ToArray(),
                    ProviderBindings: providerBindings,
                    EngineApiVersion: "rulepack-v1",
                    RuntimeFingerprint: $"sha256:{profileId}"),
                UpdateChannel: RuleProfileUpdateChannels.Stable),
            new RuleProfilePublicationMetadata(
                OwnerId: "local-single-user",
                Visibility: ArtifactVisibilityModes.LocalOnly,
                PublicationStatus: RulePackPublicationStatuses.Published,
                Review: new RulePackReviewDecision(RulePackReviewStates.NotRequired),
                Shares: []),
            new ArtifactInstallState(ArtifactInstallStates.Available),
            RegistryEntrySourceKinds.BuiltInCoreProfile);
    }

    private static RulePackRegistryEntry CreateRulePackEntry(
        string packId,
        IReadOnlyList<RulePackCapabilityDescriptor> capabilities,
        IReadOnlyList<ArtifactVersionReference>? dependencies = null,
        string version = "1.0.0")
    {
        return new RulePackRegistryEntry(
            new RulePackManifest(
                PackId: packId,
                Version: version,
                Title: $"{packId} Title",
                Author: "GM",
                Description: $"{packId} description.",
                Targets: [RulesetDefaults.Sr5],
                EngineApiVersion: "rulepack-v1",
                DependsOn: dependencies ?? [],
                ConflictsWith: [],
                Visibility: ArtifactVisibilityModes.LocalOnly,
                TrustTier: ArtifactTrustTiers.LocalOnly,
                Assets: [],
                Capabilities: capabilities,
                ExecutionPolicies: []),
            new RulePackPublicationMetadata(
                OwnerId: "local-single-user",
                Visibility: ArtifactVisibilityModes.LocalOnly,
                PublicationStatus: RulePackPublicationStatuses.Published,
                Review: new RulePackReviewDecision(RulePackReviewStates.NotRequired),
                Shares: []),
            new ArtifactInstallState(ArtifactInstallStates.Available));
    }

    private static DefaultRuleProfileRegistryService CreateRuleProfileRegistryService(IReadOnlyList<RulePackRegistryEntry> rulePacks)
    {
        return new(
            new RulesetPluginRegistry([new Sr5RulesetPlugin()]),
            new RulePackRegistryServiceStub(rulePacks),
            new RuleProfileManifestStoreStub([]),
            new RuleProfilePublicationStoreStub([]),
            new RuleProfileInstallStateStoreStub(),
            new DefaultRuntimeFingerprintService());
    }

    private static RuntimeLockInstallPreviewReceipt CreateRuntimeLockInstallPreviewFixtureA()
    {
        return new RuntimeLockInstallPreviewReceipt(
            LockId: "runtime-lock-a",
            Target: new RuleProfileApplyTarget(RuleProfileApplyTargetKinds.SessionLedger, "session-a"),
            RuntimeLock: CreateCompatibilityRuntimeLockFixtureA(),
            Changes:
            [
                new RuntimeLockInstallPreviewItem(
                    Kind: RuntimeLockInstallPreviewChangeKinds.SessionReplayRequired,
                    Summary: "runtime.lock.install.preview.session-replay-required",
                    SubjectId: "session-a",
                    RequiresConfirmation: true,
                    SummaryParameters:
                    [
                        new RulesetExplainParameter("targetId", RulesetCapabilityBridge.FromObject("session-a")),
                        new RulesetExplainParameter("targetKind", RulesetCapabilityBridge.FromObject(RuleProfileApplyTargetKinds.SessionLedger))
                    ]),
                new RuntimeLockInstallPreviewItem(
                    Kind: RuntimeLockInstallPreviewChangeKinds.RuntimeLockPinned,
                    Summary: "runtime.lock.install.preview.runtime-lock-pinned",
                    SubjectId: "runtime-lock-a",
                    SummaryParameters:
                    [
                        new RulesetExplainParameter("runtimeFingerprint", RulesetCapabilityBridge.FromObject("sha256:compat-runtime")),
                        new RulesetExplainParameter("lockId", RulesetCapabilityBridge.FromObject("runtime-lock-a"))
                    ])
            ],
            Warnings:
            [
                new RuntimeInspectorWarning(
                    Kind: RuntimeInspectorWarningKinds.Trust,
                    Severity: RuntimeInspectorWarningSeverityLevels.Info,
                    Message: "runtime.lock.install.warning.local-only",
                    SubjectId: "runtime-lock-a"),
                new RuntimeInspectorWarning(
                    Kind: RuntimeInspectorWarningKinds.ProviderBinding,
                    Severity: RuntimeInspectorWarningSeverityLevels.Warning,
                    Message: "runtime.lock.install.warning.runtime-review",
                    SubjectId: "runtime-lock-a",
                    MessageParameters:
                    [
                        new RulesetExplainParameter("rulePackCount", RulesetCapabilityBridge.FromObject(2))
                    ]),
            ],
            RequiresConfirmation: false);
    }

    private static RuntimeLockInstallPreviewReceipt CreateRuntimeLockInstallPreviewFixtureB()
    {
        return new RuntimeLockInstallPreviewReceipt(
            LockId: "runtime-lock-a",
            Target: new RuleProfileApplyTarget(RuleProfileApplyTargetKinds.SessionLedger, "session-a"),
            RuntimeLock: CreateCompatibilityRuntimeLockFixtureB(),
            Changes:
            [
                new RuntimeLockInstallPreviewItem(
                    Kind: RuntimeLockInstallPreviewChangeKinds.RuntimeLockPinned,
                    Summary: "runtime.lock.install.preview.runtime-lock-pinned",
                    SubjectId: "runtime-lock-a",
                    SummaryKey: "runtime.lock.install.preview.runtime-lock-pinned",
                    SummaryParameters:
                    [
                        new RulesetExplainParameter("lockId", RulesetCapabilityBridge.FromObject("runtime-lock-a")),
                        new RulesetExplainParameter("runtimeFingerprint", RulesetCapabilityBridge.FromObject("sha256:compat-runtime"))
                    ]),
                new RuntimeLockInstallPreviewItem(
                    Kind: RuntimeLockInstallPreviewChangeKinds.SessionReplayRequired,
                    Summary: "runtime.lock.install.preview.session-replay-required",
                    SubjectId: "session-a",
                    RequiresConfirmation: true,
                    SummaryKey: "runtime.lock.install.preview.session-replay-required",
                    SummaryParameters:
                    [
                        new RulesetExplainParameter("targetKind", RulesetCapabilityBridge.FromObject(RuleProfileApplyTargetKinds.SessionLedger)),
                        new RulesetExplainParameter("targetId", RulesetCapabilityBridge.FromObject("session-a"))
                    ])
            ],
            Warnings:
            [
                new RuntimeInspectorWarning(
                    Kind: RuntimeInspectorWarningKinds.ProviderBinding,
                    Severity: RuntimeInspectorWarningSeverityLevels.Warning,
                    Message: "runtime.lock.install.warning.runtime-review",
                    SubjectId: "runtime-lock-a",
                    MessageKey: "runtime.lock.install.warning.runtime-review",
                    MessageParameters:
                    [
                        new RulesetExplainParameter("rulePackCount", RulesetCapabilityBridge.FromObject(2))
                    ]),
                new RuntimeInspectorWarning(
                    Kind: RuntimeInspectorWarningKinds.Trust,
                    Severity: RuntimeInspectorWarningSeverityLevels.Info,
                    Message: "runtime.lock.install.warning.local-only",
                    SubjectId: "runtime-lock-a",
                    MessageKey: "runtime.lock.install.warning.local-only")
            ],
            RequiresConfirmation: true);
    }

    private static BuildKitManifest CreateBuildKitManifestFixtureA()
    {
        return new BuildKitManifest(
            BuildKitId: "starter-kit",
            Version: "1.0.0",
            Title: "Starter Kit",
            Description: "BuildKit normalization fixture.",
            Targets: [RulesetDefaults.Sr5, " SR5 "],
            RuntimeRequirements:
            [
                new BuildKitRuntimeRequirement(
                    RulesetId: " SR5 ",
                    RequiredRuntimeFingerprints: ["sha256:b", "sha256:a", "sha256:b"],
                    RequiredRulePacks:
                    [
                        new ArtifactVersionReference("house-rules", "1.0.0"),
                        new ArtifactVersionReference("combat-pack", "2.0.0")
                    ])
            ],
            Prompts:
            [
                new BuildKitPromptDescriptor(
                    PromptId: " path ",
                    Kind: BuildKitPromptKinds.Choice,
                    Label: " Path ",
                    Options:
                    [
                        new BuildKitPromptOption(" mage ", " Mage "),
                        new BuildKitPromptOption(" street ", " Street ")
                    ],
                    Required: true),
                new BuildKitPromptDescriptor(
                    PromptId: "priority",
                    Kind: BuildKitPromptKinds.Choice,
                    Label: "Priority",
                    Options:
                    [
                        new BuildKitPromptOption("A", "A"),
                        new BuildKitPromptOption("B", "B")
                    ])
            ],
            Actions:
            [
                new BuildKitActionDescriptor(
                    ActionId: " set-note ",
                    Kind: BuildKitActionKinds.SetMetadata,
                    TargetId: "workspace",
                    Notes: " starter "),
                new BuildKitActionDescriptor(
                    ActionId: "apply-path",
                    Kind: BuildKitActionKinds.ApplyChoice,
                    TargetId: "career-path",
                    PromptId: "path")
            ],
            Visibility: " local-only ",
            TrustTier: " local-only ");
    }

    private static BuildKitManifest CreateBuildKitManifestFixtureB()
    {
        return new BuildKitManifest(
            BuildKitId: "starter-kit",
            Version: "1.0.0",
            Title: "Starter Kit",
            Description: "BuildKit normalization fixture.",
            Targets: ["sr5"],
            RuntimeRequirements:
            [
                new BuildKitRuntimeRequirement(
                    RulesetId: "sr5",
                    RequiredRuntimeFingerprints: ["sha256:a", "sha256:b"],
                    RequiredRulePacks:
                    [
                        new ArtifactVersionReference("combat-pack", "2.0.0"),
                        new ArtifactVersionReference("house-rules", "1.0.0")
                    ])
            ],
            Prompts:
            [
                new BuildKitPromptDescriptor(
                    PromptId: "priority",
                    Kind: BuildKitPromptKinds.Choice,
                    Label: "Priority",
                    Options:
                    [
                        new BuildKitPromptOption("B", "B"),
                        new BuildKitPromptOption("A", "A")
                    ]),
                new BuildKitPromptDescriptor(
                    PromptId: "path",
                    Kind: BuildKitPromptKinds.Choice,
                    Label: "Path",
                    Options:
                    [
                        new BuildKitPromptOption("street", "Street"),
                        new BuildKitPromptOption("mage", "Mage")
                    ],
                    Required: true)
            ],
            Actions:
            [
                new BuildKitActionDescriptor(
                    ActionId: "apply-path",
                    Kind: BuildKitActionKinds.ApplyChoice,
                    TargetId: "career-path",
                    PromptId: "path"),
                new BuildKitActionDescriptor(
                    ActionId: "set-note",
                    Kind: BuildKitActionKinds.SetMetadata,
                    TargetId: "workspace",
                    Notes: "starter")
            ],
            Visibility: ArtifactVisibilityModes.LocalOnly,
            TrustTier: ArtifactTrustTiers.LocalOnly);
    }

    private static RuntimeLockInstallCandidate CreateRuntimeLockInstallCandidateFixtureA()
    {
        return new RuntimeLockInstallCandidate(
            TargetKind: RuleProfileApplyTargetKinds.SessionLedger,
            TargetId: "session-a",
            Entry: CreateRuntimeLockRegistryEntry("runtime-lock-a", CreateCompatibilityRuntimeLockFixtureA()),
            Diagnostics:
            [
                new RuntimeLockCompatibilityDiagnostic(
                    State: RuntimeLockCompatibilityStates.MissingPack,
                    Message: "runtime.lock.compatibility.missing-pack",
                    RequiredRulesetId: RulesetDefaults.Sr5,
                    RequiredRuntimeFingerprint: "sha256:compat-runtime",
                    MessageParameters:
                    [
                        new RulesetExplainParameter("version", RulesetCapabilityBridge.FromObject("1.0.0")),
                        new RulesetExplainParameter("packId", RulesetCapabilityBridge.FromObject("missing-pack"))
                    ]),
                new RuntimeLockCompatibilityDiagnostic(
                    State: RuntimeLockCompatibilityStates.RebindRequired,
                    Message: "runtime.lock.compatibility.rebind-required",
                    RequiredRulesetId: RulesetDefaults.Sr5,
                    RequiredRuntimeFingerprint: "sha256:compat-runtime")
            ],
            CanInstall: true);
    }

    private static RuntimeLockInstallCandidate CreateRuntimeLockInstallCandidateFixtureB()
    {
        return new RuntimeLockInstallCandidate(
            TargetKind: RuleProfileApplyTargetKinds.SessionLedger,
            TargetId: "session-a",
            Entry: CreateRuntimeLockRegistryEntry("runtime-lock-a", CreateCompatibilityRuntimeLockFixtureB()),
            Diagnostics:
            [
                new RuntimeLockCompatibilityDiagnostic(
                    State: RuntimeLockCompatibilityStates.RebindRequired,
                    Message: "runtime.lock.compatibility.rebind-required",
                    RequiredRulesetId: RulesetDefaults.Sr5,
                    RequiredRuntimeFingerprint: "sha256:compat-runtime",
                    MessageKey: "runtime.lock.compatibility.rebind-required"),
                new RuntimeLockCompatibilityDiagnostic(
                    State: RuntimeLockCompatibilityStates.MissingPack,
                    Message: "runtime.lock.compatibility.missing-pack",
                    RequiredRulesetId: RulesetDefaults.Sr5,
                    RequiredRuntimeFingerprint: "sha256:compat-runtime",
                    MessageKey: "runtime.lock.compatibility.missing-pack",
                    MessageParameters:
                    [
                        new RulesetExplainParameter("packId", RulesetCapabilityBridge.FromObject("missing-pack")),
                        new RulesetExplainParameter("version", RulesetCapabilityBridge.FromObject("1.0.0"))
                    ])
            ],
            CanInstall: false);
    }

    private static ResolvedRuntimeLock CreateCompatibilityRuntimeLockFixtureA()
    {
        return new ResolvedRuntimeLock(
            RulesetId: RulesetDefaults.Sr5,
            ContentBundles:
            [
                new ContentBundleDescriptor(
                    BundleId: "content-bundle-z",
                    RulesetId: RulesetDefaults.Sr5,
                    Version: "1.0.0",
                    Title: "Content Z",
                    Description: "Z bundle",
                    AssetPaths: ["z.xml", "a.xml"]),
                new ContentBundleDescriptor(
                    BundleId: "content-bundle-a",
                    RulesetId: RulesetDefaults.Sr5,
                    Version: "1.0.0",
                    Title: "Content A",
                    Description: "A bundle",
                    AssetPaths: ["b.xml", "a.xml"])
            ],
            RulePacks:
            [
                new ArtifactVersionReference("house-rules", "1.0.0"),
                new ArtifactVersionReference("combat-pack", "2.0.0")
            ],
            ProviderBindings: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [RulePackCapabilityIds.SessionQuickActions] = "combat-pack/session.quick-actions",
                [RulePackCapabilityIds.DeriveStat] = "house-rules/derive.stat"
            },
            EngineApiVersion: "rulepack-v1",
            RuntimeFingerprint: "sha256:compat-runtime");
    }

    private static ResolvedRuntimeLock CreateCompatibilityRuntimeLockFixtureB()
    {
        return new ResolvedRuntimeLock(
            RulesetId: " sr5 ",
            ContentBundles:
            [
                new ContentBundleDescriptor(
                    BundleId: "content-bundle-a",
                    RulesetId: " sr5 ",
                    Version: "1.0.0",
                    Title: "Content A",
                    Description: "A bundle",
                    AssetPaths: ["a.xml", "b.xml"]),
                new ContentBundleDescriptor(
                    BundleId: "content-bundle-z",
                    RulesetId: "sr5",
                    Version: "1.0.0",
                    Title: "Content Z",
                    Description: "Z bundle",
                    AssetPaths: ["a.xml", "z.xml"])
            ],
            RulePacks:
            [
                new ArtifactVersionReference("combat-pack", "2.0.0"),
                new ArtifactVersionReference("house-rules", "1.0.0")
            ],
            ProviderBindings: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [RulePackCapabilityIds.DeriveStat] = "house-rules/derive.stat",
                [RulePackCapabilityIds.SessionQuickActions] = "combat-pack/session.quick-actions"
            },
            EngineApiVersion: "rulepack-v1",
            RuntimeFingerprint: "sha256:compat-runtime");
    }

    private static RuntimeLockRegistryEntry CreateRuntimeLockRegistryEntry(string lockId, ResolvedRuntimeLock runtimeLock)
    {
        return new RuntimeLockRegistryEntry(
            LockId: lockId,
            Owner: OwnerScope.LocalSingleUser,
            Title: $"{lockId} title",
            Visibility: ArtifactVisibilityModes.LocalOnly,
            CatalogKind: RuntimeLockCatalogKinds.Saved,
            RuntimeLock: runtimeLock,
            UpdatedAtUtc: DateTimeOffset.UnixEpoch.AddHours(2),
            Install: new ArtifactInstallState(ArtifactInstallStates.Available));
    }

    private static BuildKitRegistryEntry CreateBuildKitRegistryEntry(string buildKitId, BuildKitManifest manifest)
    {
        BuildKitManifest normalizedManifest = RuntimeCompatibilityContractNormalizer.NormalizeBuildKitManifest(
            manifest with { BuildKitId = buildKitId });
        return new BuildKitRegistryEntry(
            Manifest: normalizedManifest,
            Owner: OwnerScope.LocalSingleUser,
            Visibility: ArtifactVisibilityModes.LocalOnly,
            PublicationStatus: BuildKitPublicationStatuses.Published,
            UpdatedAtUtc: DateTimeOffset.UnixEpoch.AddHours(2));
    }

    private static string FormatCompatibilityRow(HubProjectCompatibilityRow row)
    {
        return string.Join(
            "|",
            row.Kind,
            row.State,
            row.CurrentValue,
            row.RequiredValue ?? string.Empty,
            row.Notes ?? string.Empty,
            row.LabelKey ?? string.Empty,
            row.CurrentValueKey ?? string.Empty,
            row.RequiredValueKey ?? string.Empty,
            row.NotesKey ?? string.Empty,
            string.Join(",", (row.NotesParameters ?? []).OrderBy(static parameter => parameter.Name, StringComparer.Ordinal).Select(static parameter => $"{parameter.Name}:{parameter.Value.StringValue ?? parameter.Value.IntegerValue?.ToString() ?? string.Empty}")));
    }

    private static string FormatCapabilityProjection(HubProjectCapabilityDescriptorProjection capability)
    {
        return string.Join(
            "|",
            capability.CapabilityId,
            capability.ProviderId ?? string.Empty,
            capability.PackId ?? string.Empty,
            capability.SessionSafe,
            capability.Explainable,
            capability.TitleKey ?? string.Empty);
    }

    private sealed class RuleProfileRegistryServiceStub : IRuleProfileRegistryService
    {
        private readonly IReadOnlyList<RuleProfileRegistryEntry> _entries;

        public RuleProfileRegistryServiceStub(RuleProfileRegistryEntry entry)
            : this([entry])
        {
        }

        public RuleProfileRegistryServiceStub(IReadOnlyList<RuleProfileRegistryEntry> entries)
        {
            _entries = entries;
        }

        public IReadOnlyList<RuleProfileRegistryEntry> List(OwnerScope owner, string? rulesetId = null)
            => _entries;

        public RuleProfileRegistryEntry? Get(OwnerScope owner, string profileId, string? rulesetId = null)
            => _entries.FirstOrDefault(entry =>
                string.Equals(profileId, entry.Manifest.ProfileId, StringComparison.Ordinal)
                && (rulesetId is null || string.Equals(rulesetId, entry.Manifest.RulesetId, StringComparison.Ordinal)));
    }

    private sealed class RulePackRegistryServiceStub : IRulePackRegistryService
    {
        private readonly IReadOnlyList<RulePackRegistryEntry> _entries;

        public RulePackRegistryServiceStub(IReadOnlyList<RulePackRegistryEntry> entries)
        {
            _entries = entries;
        }

        public IReadOnlyList<RulePackRegistryEntry> List(OwnerScope owner, string? rulesetId = null) => _entries;

        public RulePackRegistryEntry? Get(OwnerScope owner, string packId, string? rulesetId = null)
            => _entries.FirstOrDefault(entry => string.Equals(entry.Manifest.PackId, packId, StringComparison.Ordinal));
    }

    private sealed class BuildKitRegistryServiceStub : IBuildKitRegistryService
    {
        private readonly IReadOnlyList<BuildKitRegistryEntry> _entries;

        public BuildKitRegistryServiceStub(IReadOnlyList<BuildKitRegistryEntry> entries)
        {
            _entries = entries;
        }

        public IReadOnlyList<BuildKitRegistryEntry> List(OwnerScope owner, string? rulesetId = null)
        {
            string? normalizedRulesetId = RulesetDefaults.NormalizeOptional(rulesetId);
            return _entries
                .Where(entry => normalizedRulesetId is null || entry.Manifest.Targets.Any(target => string.Equals(target, normalizedRulesetId, StringComparison.Ordinal)))
                .OrderBy(static entry => entry.Manifest.BuildKitId, StringComparer.Ordinal)
                .ToArray();
        }

        public BuildKitRegistryEntry? Get(OwnerScope owner, string buildKitId, string? rulesetId = null)
        {
            string? normalizedRulesetId = RulesetDefaults.NormalizeOptional(rulesetId);
            return _entries.FirstOrDefault(entry =>
                string.Equals(entry.Manifest.BuildKitId, buildKitId, StringComparison.Ordinal)
                && (normalizedRulesetId is null || entry.Manifest.Targets.Any(target => string.Equals(target, normalizedRulesetId, StringComparison.Ordinal))));
        }
    }

    private sealed class RuntimeInspectorServiceStub : IRuntimeInspectorService
    {
        private readonly RuntimeInspectorProjection? _projection;

        public RuntimeInspectorServiceStub(RuntimeInspectorProjection? projection)
        {
            _projection = projection;
        }

        public RuntimeInspectorProjection? GetProfileProjection(OwnerScope owner, string profileId, string? rulesetId = null) => _projection;
    }

    private sealed class RuntimeLockRegistryServiceStub : IRuntimeLockRegistryService
    {
        private readonly Dictionary<string, RuntimeLockRegistryEntry> _entries;

        public RuntimeLockRegistryServiceStub(IReadOnlyList<RuntimeLockRegistryEntry> entries)
        {
            _entries = entries.ToDictionary(static entry => entry.LockId, StringComparer.Ordinal);
        }

        public RuntimeLockRegistryPage List(OwnerScope owner, string? rulesetId = null)
        {
            RuntimeLockRegistryEntry[] entries = _entries.Values
                .Where(entry => rulesetId is null || string.Equals(entry.RuntimeLock.RulesetId, rulesetId, StringComparison.Ordinal))
                .OrderBy(static entry => entry.LockId, StringComparer.Ordinal)
                .ToArray();

            return new RuntimeLockRegistryPage(entries, entries.Length);
        }

        public RuntimeLockRegistryEntry? Get(OwnerScope owner, string lockId, string? rulesetId = null)
            => _entries.TryGetValue(lockId, out RuntimeLockRegistryEntry? entry)
               && (rulesetId is null || string.Equals(entry.RuntimeLock.RulesetId, rulesetId, StringComparison.Ordinal))
                ? entry
                : null;

        public RuntimeLockRegistryEntry Upsert(OwnerScope owner, string lockId, RuntimeLockSaveRequest request)
        {
            RuntimeLockRegistryEntry persisted = new(
                LockId: lockId,
                Owner: owner,
                Title: request.Title,
                Visibility: request.Visibility,
                CatalogKind: RuntimeLockCatalogKinds.Saved,
                RuntimeLock: request.RuntimeLock,
                UpdatedAtUtc: DateTimeOffset.UtcNow,
                Description: request.Description,
                Install: request.Install ?? new ArtifactInstallState(ArtifactInstallStates.Available));
            _entries[lockId] = persisted;
            return persisted;
        }
    }

    private sealed class RuntimeLockInstallHistoryStoreStub : IRuntimeLockInstallHistoryStore
    {
        public IReadOnlyList<RuntimeLockInstallHistoryRecord> List(OwnerScope owner, string? rulesetId = null) => [];

        public IReadOnlyList<RuntimeLockInstallHistoryRecord> GetHistory(OwnerScope owner, string lockId, string rulesetId) => [];

        public RuntimeLockInstallHistoryRecord Append(OwnerScope owner, RuntimeLockInstallHistoryRecord record) => record;
    }

    private sealed class RulePackInstallStateStoreStub : IRulePackInstallStateStore
    {
        public IReadOnlyList<RulePackInstallRecord> List(OwnerScope owner, string? rulesetId = null) => [];

        public RulePackInstallRecord? Get(OwnerScope owner, string packId, string version, string rulesetId) => null;

        public RulePackInstallRecord Upsert(OwnerScope owner, RulePackInstallRecord record) => record;
    }

    private sealed class RulePackInstallHistoryStoreStub : IRulePackInstallHistoryStore
    {
        public IReadOnlyList<RulePackInstallHistoryRecord> List(OwnerScope owner, string? rulesetId = null) => [];

        public IReadOnlyList<RulePackInstallHistoryRecord> GetHistory(OwnerScope owner, string packId, string version, string rulesetId) => [];

        public RulePackInstallHistoryRecord Append(OwnerScope owner, RulePackInstallHistoryRecord record) => record;
    }

    private sealed class RuleProfileInstallStateStoreStub : IRuleProfileInstallStateStore
    {
        public IReadOnlyList<RuleProfileInstallRecord> List(OwnerScope owner, string? rulesetId = null) => [];

        public RuleProfileInstallRecord? Get(OwnerScope owner, string profileId, string rulesetId) => null;

        public RuleProfileInstallRecord Upsert(OwnerScope owner, RuleProfileInstallRecord record) => record;
    }

    private sealed class RuleProfileManifestStoreStub : IRuleProfileManifestStore
    {
        private readonly IReadOnlyDictionary<string, RuleProfileManifestRecord> _entries;

        public RuleProfileManifestStoreStub(IReadOnlyList<RuleProfileManifestRecord> entries)
        {
            _entries = entries.ToDictionary(
                static entry => $"{entry.Manifest.ProfileId}|{entry.Manifest.RulesetId}",
                static entry => entry,
                StringComparer.Ordinal);
        }

        public IReadOnlyList<RuleProfileManifestRecord> List(OwnerScope owner, string? rulesetId = null)
            => rulesetId is null
                ? _entries.Values.ToArray()
                : _entries.Values
                    .Where(record => string.Equals(record.Manifest.RulesetId, rulesetId, StringComparison.Ordinal))
                    .ToArray();

        public RuleProfileManifestRecord? Get(OwnerScope owner, string profileId, string rulesetId)
            => _entries.GetValueOrDefault($"{profileId}|{rulesetId}");

        public RuleProfileManifestRecord Upsert(OwnerScope owner, RuleProfileManifestRecord record)
        {
            return record;
        }
    }

    private sealed class RuleProfilePublicationStoreStub : IRuleProfilePublicationStore
    {
        private readonly IReadOnlyDictionary<string, RuleProfilePublicationRecord> _entries;

        public RuleProfilePublicationStoreStub(IReadOnlyList<RuleProfilePublicationRecord> entries)
        {
            _entries = entries.ToDictionary(
                static entry => $"{entry.ProfileId}|{entry.RulesetId}",
                static entry => entry,
                StringComparer.Ordinal);
        }

        public IReadOnlyList<RuleProfilePublicationRecord> List(OwnerScope owner, string? rulesetId = null)
            => rulesetId is null
                ? _entries.Values.ToArray()
                : _entries.Values
                    .Where(record => string.Equals(record.RulesetId, rulesetId, StringComparison.Ordinal))
                    .ToArray();

        public RuleProfilePublicationRecord? Get(OwnerScope owner, string profileId, string rulesetId)
            => _entries.GetValueOrDefault($"{profileId}|{rulesetId}");

        public RuleProfilePublicationRecord Upsert(OwnerScope owner, RuleProfilePublicationRecord record)
        {
            return record;
        }
    }

    private sealed class RuleProfileInstallHistoryStoreStub : IRuleProfileInstallHistoryStore
    {
        public IReadOnlyList<RuleProfileInstallHistoryRecord> List(OwnerScope owner, string? rulesetId = null) => [];

        public IReadOnlyList<RuleProfileInstallHistoryRecord> GetHistory(OwnerScope owner, string profileId, string rulesetId) => [];

        public RuleProfileInstallHistoryRecord Append(OwnerScope owner, RuleProfileInstallHistoryRecord record) => record;
    }

    private sealed class RuntimeLockInstallServiceStub : IRuntimeLockInstallService
    {
        public RuntimeLockInstallPreviewReceipt? Preview(OwnerScope owner, string lockId, RuleProfileApplyTarget target, string? rulesetId = null) => null;

        public RuntimeLockInstallReceipt? Apply(OwnerScope owner, string lockId, RuleProfileApplyTarget target, string? rulesetId = null) => null;
    }

    private sealed class EmptyHubReviewService : IHubReviewService
    {
        public HubPublicationResult<HubReviewCatalog> ListReviews(OwnerScope owner, string? kind = null, string? itemId = null, string? rulesetId = null)
            => HubPublicationResult<HubReviewCatalog>.Implemented(new HubReviewCatalog([]));

        public HubPublicationResult<HubReviewAggregateSummary> GetAggregateSummary(string kind, string itemId, string? rulesetId = null)
            => HubPublicationResult<HubReviewAggregateSummary>.Implemented(
                new HubReviewAggregateSummary(
                    TotalReviews: 0,
                    RecommendedCount: 0,
                    NeutralCount: 0,
                    NotRecommendedCount: 0,
                    UsedAtTableCount: 0,
                    RatedReviewCount: 0,
                    AverageStars: null,
                    LatestReviewAtUtc: null));

        public HubPublicationResult<HubReviewReceipt> UpsertReview(OwnerScope owner, string kind, string itemId, HubUpsertReviewRequest? request)
            => throw new NotSupportedException();
    }

    private sealed class EmptyHubPublisherStore : IHubPublisherStore
    {
        public IReadOnlyList<HubPublisherRecord> List(OwnerScope owner) => [];

        public HubPublisherRecord? Get(OwnerScope owner, string publisherId) => null;

        public HubPublisherRecord Upsert(OwnerScope owner, HubPublisherRecord record) => throw new NotSupportedException();
    }

    private sealed class AiDigestServiceStub : IAiDigestService
    {
        public AiRuntimeSummaryProjection? GetRuntimeSummary(OwnerScope owner, string runtimeFingerprint, string? rulesetId = null)
        {
            return new AiRuntimeSummaryProjection(
                RuntimeFingerprint: "sha256:test-runtime",
                RulesetId: RulesetDefaults.Sr5,
                Title: "Seattle Ops Runtime",
                CatalogKind: RuntimeLockCatalogKinds.Saved,
                EngineApiVersion: "rulepack-v1",
                ContentBundles: ["official.sr5.base@schema-1"],
                RulePacks: ["combat-pack@1.2.0", "house-rules@1.0.0"],
                ProviderBindings: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [RulePackCapabilityIds.DeriveStat] = "combat-pack/derive.initiative"
                },
                Visibility: ArtifactVisibilityModes.LocalOnly,
                Description: "Seeded runtime for explain tests.");
        }

        public AiCharacterDigestProjection? GetCharacterDigest(OwnerScope owner, string characterId)
        {
            return new AiCharacterDigestProjection(
                CharacterId: "char-1",
                DisplayName: "Rin",
                RulesetId: RulesetDefaults.Sr5,
                RuntimeFingerprint: "sha256:test-runtime",
                Summary: new CharacterFileSummary(
                    Name: "Rin",
                    Alias: "Ghost",
                    Metatype: "Human",
                    BuildMethod: "priority",
                    CreatedVersion: "5.0",
                    AppVersion: "test",
                    Karma: 23,
                    Nuyen: 1500m,
                    Created: true),
                LastUpdatedUtc: DateTimeOffset.UnixEpoch.AddDays(1),
                HasSavedWorkspace: true);
        }

        public AiSessionDigestProjection? GetSessionDigest(OwnerScope owner, string characterId)
        {
            return new AiSessionDigestProjection(
                CharacterId: "char-1",
                DisplayName: "Rin",
                RulesetId: RulesetDefaults.Sr5,
                RuntimeFingerprint: "sha256:test-runtime",
                SelectionState: SessionRuntimeSelectionStates.Selected,
                SessionReady: true,
                BundleFreshness: SessionRuntimeBundleFreshnessStates.Current,
                RequiresBundleRefresh: false,
                ProfileId: "official.sr5.ops",
                ProfileTitle: "Official SR5 Ops");
        }
    }

    private sealed class AiDigestServiceMismatchedSessionStub : IAiDigestService
    {
        public AiRuntimeSummaryProjection? GetRuntimeSummary(OwnerScope owner, string runtimeFingerprint, string? rulesetId = null)
        {
            return new AiRuntimeSummaryProjection(
                RuntimeFingerprint: "sha256:test-runtime",
                RulesetId: RulesetDefaults.Sr5,
                Title: "Seattle Ops Runtime",
                CatalogKind: RuntimeLockCatalogKinds.Saved,
                EngineApiVersion: "rulepack-v1",
                ContentBundles: ["official.sr5.base@schema-1"],
                RulePacks: ["combat-pack@1.2.0", "house-rules@1.0.0"],
                ProviderBindings: new Dictionary<string, string>(StringComparer.Ordinal),
                Visibility: ArtifactVisibilityModes.LocalOnly,
                Description: "Seeded runtime for explain tests.");
        }

        public AiCharacterDigestProjection? GetCharacterDigest(OwnerScope owner, string characterId)
        {
            return new AiCharacterDigestProjection(
                CharacterId: "char-1",
                DisplayName: "Rin",
                RulesetId: RulesetDefaults.Sr5,
                RuntimeFingerprint: "sha256:test-runtime",
                Summary: new CharacterFileSummary(
                    Name: "Rin",
                    Alias: "Ghost",
                    Metatype: "Human",
                    BuildMethod: "priority",
                    CreatedVersion: "5.0",
                    AppVersion: "test",
                    Karma: 23,
                    Nuyen: 1500m,
                    Created: true),
                LastUpdatedUtc: DateTimeOffset.UnixEpoch.AddDays(1),
                HasSavedWorkspace: true);
        }

        public AiSessionDigestProjection? GetSessionDigest(OwnerScope owner, string characterId)
        {
            return new AiSessionDigestProjection(
                CharacterId: "char-1",
                DisplayName: "Rin",
                RulesetId: RulesetDefaults.Sr5,
                RuntimeFingerprint: "sha256:other-runtime",
                SelectionState: SessionRuntimeSelectionStates.Selected,
                SessionReady: true,
                BundleFreshness: SessionRuntimeBundleFreshnessStates.Current,
                RequiresBundleRefresh: false,
                ProfileId: "wrong-profile",
                ProfileTitle: "Wrong Profile");
        }
    }

    private sealed class ExplainTestRulesetPlugin : IRulesetPlugin
    {
        public ExplainTestRulesetPlugin()
        {
            Capabilities = new ExplainTestCapabilityHost();
            Rules = new RulesetRuleHostCapabilityAdapter(Capabilities);
            Scripts = new RulesetScriptHostCapabilityAdapter(Capabilities);
        }

        public RulesetId Id { get; } = new(RulesetDefaults.Sr5);

        public string DisplayName => "Explain Test Ruleset";

        public IRulesetSerializer Serializer { get; } = new ExplainTestSerializer();

        public IRulesetShellDefinitionProvider ShellDefinitions { get; } = new ExplainTestShellDefinitions();

        public IRulesetCatalogProvider Catalogs { get; } = new ExplainTestCatalogs();

        public IRulesetCapabilityDescriptorProvider CapabilityDescriptors { get; } = new ExplainTestCapabilityDescriptors();

        public IRulesetCapabilityHost Capabilities { get; }

        public IRulesetRuleHost Rules { get; }

        public IRulesetScriptHost Scripts { get; }
    }

    private sealed class ExplainTestSerializer : IRulesetSerializer
    {
        public RulesetId RulesetId { get; } = new(RulesetDefaults.Sr5);

        public int SchemaVersion => 1;

        public WorkspacePayloadEnvelope Wrap(string payloadKind, string payload)
            => new(RulesetDefaults.Sr5, SchemaVersion, payloadKind, payload);
    }

    private sealed class ExplainTestShellDefinitions : IRulesetShellDefinitionProvider
    {
        public IReadOnlyList<Chummer.Contracts.Presentation.AppCommandDefinition> GetCommands() => [];

        public IReadOnlyList<Chummer.Contracts.Presentation.NavigationTabDefinition> GetNavigationTabs() => [];
    }

    private sealed class ExplainTestCatalogs : IRulesetCatalogProvider
    {
        public IReadOnlyList<Chummer.Contracts.Presentation.WorkspaceSurfaceActionDefinition> GetWorkspaceActions() => [];
    }

    private sealed class ExplainTestCapabilityDescriptors : IRulesetCapabilityDescriptorProvider
    {
        public IReadOnlyList<RulesetCapabilityDescriptor> GetCapabilityDescriptors()
        {
            return
            [
                new RulesetCapabilityDescriptor(
                    CapabilityId: RulePackCapabilityIds.DeriveStat,
                    InvocationKind: RulesetCapabilityInvocationKinds.Rule,
                    Title: "Initiative",
                    Explainable: true,
                    SessionSafe: true,
                    DefaultGasBudget: new RulesetGasBudget(1000, 5000, 1024),
                    MaximumGasBudget: new RulesetGasBudget(2000, 10000, 2048),
                    TitleKey: "ruleset.capability.derive.stat.title")
            ];
        }
    }

    private sealed class ExplainTestCapabilityHost : IRulesetCapabilityHost
    {
        public ValueTask<RulesetCapabilityInvocationResult> InvokeAsync(RulesetCapabilityInvocationRequest request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            return ValueTask.FromResult(new RulesetCapabilityInvocationResult(
                Success: true,
                Output: RulesetCapabilityBridge.FromObject(14),
                Diagnostics:
                [
                    new RulesetCapabilityDiagnostic(
                        Code: "soft-cap",
                        Message: "ruleset.diagnostic.soft-cap",
                        Severity: RulesetCapabilityDiagnosticSeverities.Warning,
                        MessageKey: "ruleset.diagnostic.soft-cap",
                        MessageParameters:
                        [
                            new RulesetExplainParameter("capabilityId", RulesetCapabilityBridge.FromObject(request.CapabilityId))
                        ])
                ],
                Explain: new RulesetExplainTrace(
                    TargetKey: "initiative.total",
                    FinalValue: RulesetCapabilityBridge.FromObject(14),
                    SummaryKey: "ruleset.explain.summary.derived-value",
                    SummaryParameters:
                    [
                        new RulesetExplainParameter("targetKey", RulesetCapabilityBridge.FromObject("initiative.total")),
                        new RulesetExplainParameter("finalValue", RulesetCapabilityBridge.FromObject(14))
                    ],
                    Providers:
                    [
                        new RulesetProviderTrace(
                            ProviderId: "combat-pack/derive.initiative",
                            CapabilityId: request.CapabilityId,
                            PackId: "combat-pack",
                            Success: true,
                            Steps:
                            [
                                new RulesetTraceStep(
                                    ProviderId: "combat-pack/derive.initiative",
                                    CapabilityId: request.CapabilityId,
                                    PackId: "combat-pack",
                                    ExplanationKey: "ruleset.trace.initiative.base",
                                    ExplanationParameters:
                                    [
                                        new RulesetExplainParameter("reaction", RulesetCapabilityBridge.FromObject(5)),
                                        new RulesetExplainParameter("intuition", RulesetCapabilityBridge.FromObject(4))
                                    ],
                                    Category: "derived-value",
                                    Modifier: 9m,
                                    Certain: true,
                                    RuleId: "sr5.combat.initiative",
                                    Evidence:
                                    [
                                        new RulesetEvidencePointer(
                                            Kind: RulesetEvidencePointerKinds.RuleReference,
                                            Pointer: "sr5.combat.initiative",
                                            LabelKey: "ruleset.explain.evidence.rule-reference",
                                            LabelParameters:
                                            [
                                                new RulesetExplainParameter("ruleId", RulesetCapabilityBridge.FromObject("sr5.combat.initiative"))
                                            ],
                                            ProviderId: "combat-pack/derive.initiative",
                                            PackId: "combat-pack",
                                            RuleId: "sr5.combat.initiative")
                                    ])
                            ],
                            GasUsage: new RulesetGasUsage(100, 220, 4096),
                            Evidence:
                            [
                                new RulesetEvidencePointer(
                                    Kind: RulesetEvidencePointerKinds.RulePack,
                                    Pointer: "combat-pack",
                                    LabelKey: "ruleset.explain.evidence.rulepack",
                                    LabelParameters:
                                    [
                                        new RulesetExplainParameter("packId", RulesetCapabilityBridge.FromObject("combat-pack"))
                                    ],
                                    ProviderId: "combat-pack/derive.initiative",
                                    PackId: "combat-pack")
                            ])
                    ],
                    AggregateGasUsage: new RulesetGasUsage(100, 220, 4096),
                    RuntimeFingerprint: "sha256:test-runtime",
                    ProfileId: "official.sr5.ops",
                    Evidence:
                    [
                        new RulesetEvidencePointer(
                            Kind: RulesetEvidencePointerKinds.RuntimeLock,
                            Pointer: "sha256:test-runtime",
                            LabelKey: "ruleset.explain.evidence.runtime-lock",
                            LabelParameters:
                            [
                                new RulesetExplainParameter("runtimeFingerprint", RulesetCapabilityBridge.FromObject("sha256:test-runtime"))
                            ]),
                        new RulesetEvidencePointer(
                            Kind: RulesetEvidencePointerKinds.RuleProfile,
                            Pointer: "official.sr5.ops",
                            LabelKey: "ruleset.explain.evidence.rule-profile",
                            LabelParameters:
                            [
                                new RulesetExplainParameter("profileId", RulesetCapabilityBridge.FromObject("official.sr5.ops"))
                            ])
                    ])));
        }
    }

    private static string ToComparableChange(RuntimeLockDiffChange change)
        => string.Join(
            "|",
            change.Kind,
            change.SubjectId,
            change.BeforeValue ?? string.Empty,
            change.AfterValue ?? string.Empty,
            change.ReasonKey,
            string.Join(
                ",",
                change.ReasonParameters
                    .OrderBy(parameter => parameter.Name, StringComparer.Ordinal)
                    .Select(parameter => $"{parameter.Name}:{parameter.Value.Kind}:{parameter.Value.StringValue ?? parameter.Value.IntegerValue?.ToString() ?? parameter.Value.NumberValue?.ToString() ?? parameter.Value.DecimalValue?.ToString() ?? parameter.Value.BooleanValue?.ToString() ?? "null"}")));

    private static AiRuntimeSummaryProjection CreateRuntimeSummaryFixture()
    {
        return new AiRuntimeSummaryProjection(
            RuntimeFingerprint: "sha256:golden-runtime",
            RulesetId: RulesetDefaults.Sr5,
            Title: "Official SR5 Runtime",
            CatalogKind: RuntimeLockCatalogKinds.Published,
            EngineApiVersion: "engine-v2",
            ContentBundles: ["core", "street-wyrd"],
            RulePacks: ["combat-pack", "quality-pack"],
            ProviderBindings: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [RulePackCapabilityIds.DeriveStat] = "combat-pack/derive.initiative",
                [RulePackCapabilityIds.SessionQuickActions] = "combat-pack/session.quickaction"
            },
            Visibility: ArtifactVisibilityModes.Public,
            Description: "Canonical runtime fixture");
    }

    private static ExplainTraceDto CreateExplainTraceFixture()
    {
        ExplainProvenanceDto provenance = new(
            RuntimeFingerprint: "sha256:golden-runtime",
            RulesetId: RulesetDefaults.Sr5,
            EngineApiVersion: "engine-v2",
            CatalogKind: RuntimeLockCatalogKinds.Published,
            RuntimeTitle: "Official SR5 Runtime",
            ProfileId: "official.sr5.ops",
            ProfileTitle: "Operations Profile",
            ProviderId: "combat-pack/derive.initiative",
            PackId: "combat-pack",
            RulePacks: ["combat-pack", "quality-pack"],
            ProviderBindings: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [RulePackCapabilityIds.DeriveStat] = "combat-pack/derive.initiative",
                [RulePackCapabilityIds.SessionQuickActions] = "combat-pack/session.quickaction"
            });
        ExplainEvidencePointerDto[] evidence =
        [
            new ExplainEvidencePointerDto(
                Kind: RulesetEvidencePointerKinds.RuntimeLock,
                Pointer: "sha256:golden-runtime",
                LabelKey: "ruleset.explain.evidence.runtime-lock",
                LabelParameters:
                [
                    new RulesetExplainParameter("runtimeFingerprint", RulesetCapabilityBridge.FromObject("sha256:golden-runtime"))
                ]),
            new ExplainEvidencePointerDto(
                Kind: RulesetEvidencePointerKinds.RuleProfile,
                Pointer: "official.sr5.ops",
                LabelKey: "ruleset.explain.evidence.rule-profile",
                LabelParameters:
                [
                    new RulesetExplainParameter("profileId", RulesetCapabilityBridge.FromObject("official.sr5.ops"))
                ])
        ];

        return new ExplainTraceDto(
            TargetKey: "initiative.total",
            FinalValue: RulesetCapabilityBridge.FromObject(14),
            SummaryKey: "ruleset.explain.summary.derived-value",
            SummaryParameters:
            [
                new RulesetExplainParameter("targetKey", RulesetCapabilityBridge.FromObject("initiative.total")),
                new RulesetExplainParameter("finalValue", RulesetCapabilityBridge.FromObject(14))
            ],
            Steps:
            [
                new TraceStepDto(
                    ProviderId: "combat-pack/derive.initiative",
                    CapabilityId: RulePackCapabilityIds.DeriveStat,
                    PackId: "combat-pack",
                    ExplanationKey: "ruleset.trace.initiative.base",
                    ExplanationParameters:
                    [
                        new RulesetExplainParameter("reaction", RulesetCapabilityBridge.FromObject(5)),
                        new RulesetExplainParameter("intuition", RulesetCapabilityBridge.FromObject(4))
                    ],
                    Category: "derived-value",
                    Modifier: 9m,
                    Certain: true,
                    RuleId: "sr5.combat.initiative",
                    Evidence:
                    [
                        new ExplainEvidencePointerDto(
                            Kind: RulesetEvidencePointerKinds.RuleReference,
                            Pointer: "sr5.combat.initiative",
                            LabelKey: "ruleset.explain.evidence.rule-reference",
                            LabelParameters:
                            [
                                new RulesetExplainParameter("ruleId", RulesetCapabilityBridge.FromObject("sr5.combat.initiative"))
                            ],
                            ProviderId: "combat-pack/derive.initiative",
                            PackId: "combat-pack",
                            RuleId: "sr5.combat.initiative")
                    ]),
                new TraceStepDto(
                    ProviderId: "combat-pack/derive.initiative",
                    CapabilityId: RulePackCapabilityIds.DeriveStat,
                    PackId: "combat-pack",
                    ExplanationKey: "ruleset.diagnostic.soft-cap",
                    ExplanationParameters:
                    [
                        new RulesetExplainParameter("capabilityId", RulesetCapabilityBridge.FromObject(RulePackCapabilityIds.DeriveStat))
                    ],
                    Category: "diagnostic",
                    Modifier: null,
                    Certain: null,
                    RuleId: null)
            ],
            Provenance: provenance,
            Evidence: evidence,
            ProvenanceEnvelope: new ExplainProvenanceEnvelopeDto(
                Schema: ExplainEnvelopeSchemas.ProvenanceV1,
                Provenance: provenance,
                CapabilityId: RulePackCapabilityIds.DeriveStat,
                ProviderId: "combat-pack/derive.initiative",
                PackId: "combat-pack"),
            EvidenceEnvelope: new ExplainEvidenceEnvelopeDto(
                Schema: ExplainEnvelopeSchemas.EvidenceV1,
                Pointers: evidence,
                CapabilityId: RulePackCapabilityIds.DeriveStat,
                ProviderId: "combat-pack/derive.initiative",
                PackId: "combat-pack"));
    }

    private static ExplainCounterfactualInput CreateCounterfactualFixture(string counterfactualId, string outcomeKind, int value, int displayOrder)
    {
        return new ExplainCounterfactualInput(
            CounterfactualId: counterfactualId,
            OutcomeKind: outcomeKind,
            LabelKey: $"counterfactual.{counterfactualId}",
            LabelParameters: [],
            Value: RulesetCapabilityBridge.FromObject(value),
            ExplainTrace: CreateExplainTraceFixture() with
            {
                FinalValue = RulesetCapabilityBridge.FromObject(value),
                SummaryParameters =
                [
                    new RulesetExplainParameter("targetKey", RulesetCapabilityBridge.FromObject("initiative.total")),
                    new RulesetExplainParameter("finalValue", RulesetCapabilityBridge.FromObject(value))
                ]
            },
            Validation: new ValidationSummary(
                ScopeKind: "counterfactual",
                ScopeId: counterfactualId,
                State: ValidationSummaryStates.Warnings,
                SummaryKey: "validation.summary.warnings",
                SummaryParameters: [],
                TotalCount: 1,
                ErrorCount: 0,
                WarningCount: 1,
                InfoCount: 0,
                Failures:
                [
                    new ValidationFailureEnvelope(
                        FailureId: $"{counterfactualId}:warning",
                        Code: "counterfactual.warning",
                        Severity: RulesetCapabilityDiagnosticSeverities.Warning,
                        MessageKey: "validation.warning.counterfactual",
                        MessageParameters: [])
                ]),
            Delta: CreateRuntimeLockDiffFixture(),
            LegalityState: ValidationSummaryStates.Warnings,
            DisplayOrder: displayOrder);
    }

    private static RuntimeLockDiffProjection CreateRuntimeLockDiffFixture()
    {
        DefaultRuntimeLockDiffService service = new();

        ResolvedRuntimeLock before = new(
            RulesetId: RulesetDefaults.Sr5,
            ContentBundles:
            [
                new ContentBundleDescriptor(
                    BundleId: "official.sr5.base",
                    RulesetId: RulesetDefaults.Sr5,
                    Version: "schema-1",
                    Title: "SR5 Base",
                    Description: "Built-in base content.",
                    AssetPaths: ["data/", "lang/"])
            ],
            RulePacks:
            [
                new ArtifactVersionReference("combat-pack", "1.0.0")
            ],
            ProviderBindings: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [RulePackCapabilityIds.DeriveStat] = "combat-pack/derive.initiative"
            },
            EngineApiVersion: "engine-v1",
            RuntimeFingerprint: "sha256:before");
        ResolvedRuntimeLock after = new(
            RulesetId: RulesetDefaults.Sr5,
            ContentBundles:
            [
                new ContentBundleDescriptor(
                    BundleId: "campaign.seattle",
                    RulesetId: RulesetDefaults.Sr5,
                    Version: "2026.03",
                    Title: "Seattle Campaign",
                    Description: "Campaign bundle.",
                    AssetPaths: ["data/", "media/"]),
                new ContentBundleDescriptor(
                    BundleId: "official.sr5.base",
                    RulesetId: RulesetDefaults.Sr5,
                    Version: "schema-1",
                    Title: "SR5 Base",
                    Description: "Built-in base content.",
                    AssetPaths: ["data/", "lang/"])
            ],
            RulePacks:
            [
                new ArtifactVersionReference("combat-pack", "1.1.0"),
                new ArtifactVersionReference("quality-pack", "2.0.0")
            ],
            ProviderBindings: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [RulePackCapabilityIds.DeriveStat] = "combat-pack/derive.initiative.v2",
                [RulePackCapabilityIds.SessionQuickActions] = "quality-pack/session.quickaction"
            },
            EngineApiVersion: "engine-v2",
            RuntimeFingerprint: "sha256:after");

        return service.Diff(before, after);
    }

    private static SessionLedger CreateSessionLedgerFixture()
    {
        CharacterVersionReference baseCharacterVersion = new(
            CharacterId: "char-1",
            VersionId: "ver-1",
            RulesetId: RulesetDefaults.Sr5,
            RuntimeFingerprint: "sha256:golden-runtime");

        return new SessionLedger(
            OverlayId: "overlay-1",
            BaseCharacterVersion: baseCharacterVersion,
            Events:
            [
                new SessionEventEnvelope(
                    EventId: "evt-1",
                    OverlayId: "overlay-1",
                    BaseCharacterVersion: baseCharacterVersion,
                    DeviceId: "device-1",
                    ActorId: "actor-1",
                    Sequence: 1,
                    EventType: SessionEventTypes.TrackerIncrement,
                    Payload: new Dictionary<string, RulesetCapabilityValue>(StringComparer.Ordinal)
                    {
                        ["amount"] = RulesetCapabilityBridge.FromObject(2),
                        ["trackerId"] = RulesetCapabilityBridge.FromObject("stun")
                    },
                    CreatedAtUtc: DateTimeOffset.Parse("2026-03-09T00:00:00+00:00"),
                    AppliedAtUtc: DateTimeOffset.Parse("2026-03-09T00:00:03+00:00"),
                    ParentEventId: null,
                    SyncCursor: "cursor-1",
                    ProviderId: "combat-pack/session.quickaction",
                    PackId: "combat-pack",
                    Schema: SessionEventEnvelopeSchemas.SessionEventsVnext)
            ],
            BaselineSnapshotId: "snapshot-1",
            NextSequence: 2);
    }

    private static Sr4ParityCorpusFixture CreateSr4ParityCorpusFixture()
    {
        Sr4RulesetPlugin sr4 = new();

        RulesetCapabilityInvocationResult deriveResult = sr4.Capabilities
            .InvokeAsync(
                new RulesetCapabilityInvocationRequest(
                    CapabilityId: RulePackCapabilityIds.DeriveStat,
                    InvocationKind: RulesetCapabilityInvocationKinds.Rule,
                    Arguments:
                    [
                        new RulesetCapabilityArgument("baseValue", RulesetCapabilityBridge.FromObject(7)),
                        new RulesetCapabilityArgument("modifier", RulesetCapabilityBridge.FromObject(3))
                ]),
            CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        RulesetCapabilityInvocationResult initiativeResult = sr4.Capabilities
            .InvokeAsync(
                new RulesetCapabilityInvocationRequest(
                    CapabilityId: RulePackCapabilityIds.DeriveInitiative,
                    InvocationKind: RulesetCapabilityInvocationKinds.Rule,
                    Arguments:
                    [
                        new RulesetCapabilityArgument("reaction", RulesetCapabilityBridge.FromObject(4)),
                        new RulesetCapabilityArgument("intuition", RulesetCapabilityBridge.FromObject(5)),
                        new RulesetCapabilityArgument("initiativeDice", RulesetCapabilityBridge.FromObject(1))
                    ]),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        RulesetCapabilityInvocationResult quickActionsResult = sr4.Capabilities
            .InvokeAsync(
                new RulesetCapabilityInvocationRequest(
                    CapabilityId: RulePackCapabilityIds.SessionQuickActions,
                    InvocationKind: RulesetCapabilityInvocationKinds.Script,
                    Arguments: []),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        return new Sr4ParityCorpusFixture(
            RulesetId: RulesetDefaults.Sr4,
            RuntimeProfileId: "official.sr4.core",
            CapabilityCases:
            [
                ToSr4ParityCorpusCase(deriveResult, RulesetCapabilityInvocationKinds.Rule, RulePackCapabilityIds.DeriveStat),
                ToSr4ParityCorpusCase(initiativeResult, RulesetCapabilityInvocationKinds.Rule, RulePackCapabilityIds.DeriveInitiative),
                ToSr4ParityCorpusCase(quickActionsResult, RulesetCapabilityInvocationKinds.Script, RulePackCapabilityIds.SessionQuickActions)
            ]);
    }

    private static Sr5ParityCorpusFixture CreateSr5ParityCorpusFixture()
    {
        Sr5RulesetPlugin sr5 = new();

        RulesetCapabilityInvocationResult deriveResult = sr5.Capabilities
            .InvokeAsync(
                new RulesetCapabilityInvocationRequest(
                    CapabilityId: RulePackCapabilityIds.DeriveStat,
                    InvocationKind: RulesetCapabilityInvocationKinds.Rule,
                    Arguments:
                    [
                        new RulesetCapabilityArgument("baseValue", RulesetCapabilityBridge.FromObject(3)),
                        new RulesetCapabilityArgument("modifier", RulesetCapabilityBridge.FromObject(2))
                    ]),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        RulesetCapabilityInvocationResult initiativeResult = sr5.Capabilities
            .InvokeAsync(
                new RulesetCapabilityInvocationRequest(
                    CapabilityId: RulePackCapabilityIds.DeriveInitiative,
                    InvocationKind: RulesetCapabilityInvocationKinds.Rule,
                    Arguments:
                    [
                        new RulesetCapabilityArgument("reaction", RulesetCapabilityBridge.FromObject(5)),
                        new RulesetCapabilityArgument("intuition", RulesetCapabilityBridge.FromObject(5)),
                        new RulesetCapabilityArgument("initiativeDice", RulesetCapabilityBridge.FromObject(2))
                    ]),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        RulesetCapabilityInvocationResult quickActionsResult = sr5.Capabilities
            .InvokeAsync(
                new RulesetCapabilityInvocationRequest(
                    CapabilityId: RulePackCapabilityIds.SessionQuickActions,
                    InvocationKind: RulesetCapabilityInvocationKinds.Script,
                    Arguments: []),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        return new Sr5ParityCorpusFixture(
            RulesetId: RulesetDefaults.Sr5,
            RuntimeProfileId: "official.sr5.core",
            CapabilityCases:
            [
                ToSr5ParityCorpusCase(deriveResult, RulesetCapabilityInvocationKinds.Rule, RulePackCapabilityIds.DeriveStat),
                ToSr5ParityCorpusCase(initiativeResult, RulesetCapabilityInvocationKinds.Rule, RulePackCapabilityIds.DeriveInitiative),
                ToSr5ParityCorpusCase(quickActionsResult, RulesetCapabilityInvocationKinds.Script, RulePackCapabilityIds.SessionQuickActions)
            ]);
    }

    private static Sr6ParityCorpusFixture CreateSr6ParityCorpusFixture()
    {
        Sr6RulesetPlugin sr6 = new();

        RulesetCapabilityInvocationResult deriveResult = sr6.Capabilities
            .InvokeAsync(
                new RulesetCapabilityInvocationRequest(
                    CapabilityId: RulePackCapabilityIds.DeriveStat,
                    InvocationKind: RulesetCapabilityInvocationKinds.Rule,
                    Arguments:
                    [
                        new RulesetCapabilityArgument("baseValue", RulesetCapabilityBridge.FromObject(8)),
                        new RulesetCapabilityArgument("modifier", RulesetCapabilityBridge.FromObject(4))
                ]),
            CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        RulesetCapabilityInvocationResult initiativeResult = sr6.Capabilities
            .InvokeAsync(
                new RulesetCapabilityInvocationRequest(
                    CapabilityId: RulePackCapabilityIds.DeriveInitiative,
                    InvocationKind: RulesetCapabilityInvocationKinds.Rule,
                    Arguments:
                    [
                        new RulesetCapabilityArgument("reaction", RulesetCapabilityBridge.FromObject(5)),
                        new RulesetCapabilityArgument("intuition", RulesetCapabilityBridge.FromObject(4)),
                        new RulesetCapabilityArgument("initiativeDice", RulesetCapabilityBridge.FromObject(2))
                    ]),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        RulesetCapabilityInvocationResult quickActionsResult = sr6.Capabilities
            .InvokeAsync(
                new RulesetCapabilityInvocationRequest(
                    CapabilityId: RulePackCapabilityIds.SessionQuickActions,
                    InvocationKind: RulesetCapabilityInvocationKinds.Script,
                    Arguments: []),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        return new Sr6ParityCorpusFixture(
            RulesetId: RulesetDefaults.Sr6,
            RuntimeProfileId: "official.sr6.core",
            CapabilityCases:
            [
                ToSr6ParityCorpusCase(deriveResult, RulesetCapabilityInvocationKinds.Rule, RulePackCapabilityIds.DeriveStat),
                ToSr6ParityCorpusCase(initiativeResult, RulesetCapabilityInvocationKinds.Rule, RulePackCapabilityIds.DeriveInitiative),
                ToSr6ParityCorpusCase(quickActionsResult, RulesetCapabilityInvocationKinds.Script, RulePackCapabilityIds.SessionQuickActions)
            ]);
    }

    private static Sr6ParityCorpusCapabilityCase ToSr6ParityCorpusCase(
        RulesetCapabilityInvocationResult result,
        string invocationKind,
        string capabilityId)
    {
        RulesetProviderTrace? provider = result.Explain?.Providers.FirstOrDefault();
        return new Sr6ParityCorpusCapabilityCase(
            InvocationKind: invocationKind,
            CapabilityId: capabilityId,
            Success: result.Success,
            DiagnosticKeys: result.Diagnostics.Select(static diagnostic => diagnostic.MessageKey ?? diagnostic.Code).ToArray(),
            Output: result.Output,
            ExplainSummaryKey: result.Explain?.SummaryKey,
            ExplainProviderId: provider?.ProviderId,
            ExplainPackId: provider?.PackId);
    }

    private static Sr4ParityCorpusCapabilityCase ToSr4ParityCorpusCase(
        RulesetCapabilityInvocationResult result,
        string invocationKind,
        string capabilityId)
    {
        RulesetProviderTrace? provider = result.Explain?.Providers.FirstOrDefault();
        return new Sr4ParityCorpusCapabilityCase(
            InvocationKind: invocationKind,
            CapabilityId: capabilityId,
            Success: result.Success,
            DiagnosticKeys: result.Diagnostics.Select(static diagnostic => diagnostic.MessageKey ?? diagnostic.Code).ToArray(),
            Output: result.Output,
            ExplainSummaryKey: result.Explain?.SummaryKey,
            ExplainProviderId: provider?.ProviderId,
            ExplainPackId: provider?.PackId);
    }

    private static Sr5ParityCorpusCapabilityCase ToSr5ParityCorpusCase(
        RulesetCapabilityInvocationResult result,
        string invocationKind,
        string capabilityId)
    {
        RulesetProviderTrace? provider = result.Explain?.Providers.FirstOrDefault();
        return new Sr5ParityCorpusCapabilityCase(
            InvocationKind: invocationKind,
            CapabilityId: capabilityId,
            Success: result.Success,
            DiagnosticKeys: result.Diagnostics.Select(static diagnostic => diagnostic.MessageKey ?? diagnostic.Code).ToArray(),
            Output: result.Output,
            ExplainSummaryKey: result.Explain?.SummaryKey,
            ExplainProviderId: provider?.ProviderId,
            ExplainPackId: provider?.PackId);
    }

    private static void AssertGoldenJsonFixture(string fixtureName, object value)
    {
        string fixturePath = Path.Combine(GetRepositoryRoot(), "Chummer.CoreEngine.Tests", "Fixtures", "Contracts", fixtureName);
        string expected = File.ReadAllText(fixturePath).Replace("\r\n", "\n").TrimEnd();
        string actual = JsonSerializer.Serialize(value, GoldenJsonOptions).Replace("\r\n", "\n").TrimEnd();
        AssertEx.Equal(expected, actual, $"Golden JSON fixture '{fixtureName}' drifted.");
    }

    private static void RepoBoundaryGuardsHostedContractsAndSharedContractOwnership()
    {
        string repositoryRoot = GetRepositoryRoot();
        string coreContractsRoot = Path.Combine(repositoryRoot, "Chummer.Contracts");
        string localRunContractsRoot = Path.Combine(repositoryRoot, "Chummer.Run.Contracts");
        string runContractsRoot = Path.Combine(GetSiblingRepoRoot("chummer.run-services"), "Chummer.Run.Contracts");
        string hubRegistryContractsRoot = Path.Combine(GetSiblingRepoRoot("chummer-hub-registry"), "Chummer.Hub.Registry.Contracts", "Compatibility");
        string coreEngineSolutionText = File.ReadAllText(Path.Combine(repositoryRoot, "Chummer.CoreEngine.sln"));
        string normalizedCoreEngineSolutionText = coreEngineSolutionText.Replace('\\', '/');
        string presentationContractsRoot = Path.Combine(repositoryRoot, "Chummer.Presentation.Contracts");
        string runServicesContractsRoot = Path.Combine(repositoryRoot, "Chummer.RunServices.Contracts");
        AssertEx.True(!Directory.Exists(presentationContractsRoot), "Temporary project root 'Chummer.Presentation.Contracts' should be deleted.");
        AssertEx.True(!Directory.Exists(runServicesContractsRoot), "Temporary project root 'Chummer.RunServices.Contracts' should be deleted.");
        AssertEx.True(!Directory.Exists(localRunContractsRoot), "Core repo must not keep a repo-local Chummer.Run.Contracts source mirror after owner-repo cutover.");

        string corePresentationContractsDirectory = Path.Combine(coreContractsRoot, "Presentation");
        string runPresentationContractsDirectory = Path.Combine(runContractsRoot, "CompatCore", "Presentation");
        string[] canonicalPresentationContracts =
        [
            "AppCommandCatalogResponse.cs",
            "AppCommandDefinition.cs",
            "AppCommandIds.cs",
            "BuildLabWorkspaceContracts.cs",
            "GeneratedAssetContracts.cs",
            "NavigationTabCatalogResponse.cs",
            "NavigationTabDefinition.cs",
            "WorkflowSurfaceContracts.cs",
            "WorkspaceSurfaceActionDefinition.cs",
            "BrowseQueryContracts.cs",
            "BrowseWorkspaceContracts.cs",
            "BuildKitWorkbenchContracts.cs",
            "DesignTokenContracts.cs",
            "JournalPanelContracts.cs",
            "RulePackWorkbenchContracts.cs",
            "ShellBootstrapContracts.cs"
        ];

        foreach (string fileName in canonicalPresentationContracts)
        {
            AssertEx.True(
                File.Exists(Path.Combine(runPresentationContractsDirectory, fileName)),
                $"Canonical presentation contract '{fileName}' should live in the owner repo under chummer6-hub/Chummer.Run.Contracts/CompatCore/Presentation.");
        }
        AssertEx.True(
            !Directory.Exists(corePresentationContractsDirectory)
            || !Directory.EnumerateFiles(corePresentationContractsDirectory, "*.cs", SearchOption.TopDirectoryOnly).Any(),
            "Engine-owned contracts must not keep presentation DTO source under Chummer.Contracts/Presentation.");

        string coreAiContractsDirectory = Path.Combine(runContractsRoot, "CompatCore", "AI");
        string[] canonicalAiContracts =
        [
            "AiActionPreviewContracts.cs",
            "AiApprovalContracts.cs",
            "AiBuildIdeaCatalogContracts.cs",
            "AiCoachLaunchContracts.cs",
            "AiConversationCatalogContracts.cs",
            "AiDigestContracts.cs",
            "AiEvaluationContracts.cs",
            "AiExplainContracts.cs",
            "AiGatewayContracts.cs",
            "AiHistoryDraftContracts.cs",
            "AiHubProjectSearchContracts.cs",
            "AiMediaAssetContracts.cs",
            "AiMediaContracts.cs",
            "AiMediaQueueContracts.cs",
            "AiPortraitPromptContracts.cs",
            "AiPromptRegistryContracts.cs",
            "AiRecapDraftContracts.cs",
            "AiTranscriptContracts.cs",
            "BuildIdeaCardContracts.cs"
        ];

        foreach (string fileName in canonicalAiContracts)
        {
            AssertEx.True(
                File.Exists(Path.Combine(coreAiContractsDirectory, fileName)),
                $"Canonical AI contract '{fileName}' should live in the owner repo under chummer6-hub/Chummer.Run.Contracts/CompatCore/AI.");
        }

        string coreHubContractsDirectory = Path.Combine(runContractsRoot, "CompatCore", "Hub");
        string[] canonicalHubContracts =
        [
            "HubCatalogContracts.cs",
            "HubProjectCompatibilityContracts.cs",
            "HubProjectDetailContracts.cs",
            "HubProjectInstallPreviewContracts.cs",
            "HubPublisherContracts.cs",
            "HubReviewContracts.cs"
        ];

        foreach (string fileName in canonicalHubContracts)
        {
            AssertEx.True(
                File.Exists(Path.Combine(coreHubContractsDirectory, fileName)),
                $"Canonical hub contract '{fileName}' should live in the owner repo under chummer6-hub/Chummer.Run.Contracts/CompatCore/Hub.");
        }
        AssertEx.True(
            File.Exists(Path.Combine(hubRegistryContractsRoot, "HubPublicationContracts.cs")),
            "Publication and moderation compatibility contracts must live in the owner repo under chummer6-hub-registry/Chummer.Hub.Registry.Contracts/Compatibility.");

        string coreContentContractsDirectory = Path.Combine(coreContractsRoot, "Content");
        string[] coreOwnedRuntimeInstallAndBuildKitContracts =
        [
            "RuntimeLockInstallContracts.cs",
            "RuntimeLockRegistryContracts.cs",
            "BuildKitRegistryContracts.cs",
            "BuildKitApplicationContracts.cs",
            "ArtifactContracts.cs"
        ];

        foreach (string fileName in coreOwnedRuntimeInstallAndBuildKitContracts)
        {
            string canonicalPath = Path.Combine(coreContentContractsDirectory, fileName);
            AssertEx.True(
                File.Exists(canonicalPath),
                $"A6.1 canonical contract '{fileName}' should live under Chummer.Contracts/Content.");
        }

        string runtimeLockInstallContractsText = File.ReadAllText(Path.Combine(coreContentContractsDirectory, "RuntimeLockInstallContracts.cs"));
        AssertEx.True(
            runtimeLockInstallContractsText.Contains("BuildKitSelection", StringComparison.Ordinal)
            && runtimeLockInstallContractsText.Contains("RuntimeLockInstallReceipt", StringComparison.Ordinal),
            "Runtime lock install DTO ownership should keep BuildKit-selection install payloads in Chummer.Contracts.");

        string runtimeLockRegistryContractsText = File.ReadAllText(Path.Combine(coreContentContractsDirectory, "RuntimeLockRegistryContracts.cs"));
        AssertEx.True(
            runtimeLockRegistryContractsText.Contains("RuntimeLockCompatibilityDiagnostic", StringComparison.Ordinal)
            && runtimeLockRegistryContractsText.Contains("RuntimeLockInstallPreviewReceipt", StringComparison.Ordinal),
            "Runtime compatibility diagnostics and install preview receipts should remain engine-owned contracts.");

        string buildKitApplicationContractsText = File.ReadAllText(Path.Combine(coreContentContractsDirectory, "BuildKitApplicationContracts.cs"));
        AssertEx.True(
            buildKitApplicationContractsText.Contains("BuildKitValidationReceipt", StringComparison.Ordinal)
            && buildKitApplicationContractsText.Contains("BuildKitApplicationReceipt", StringComparison.Ordinal),
            "BuildKit validation and application DTOs should remain engine-owned contracts.");

        string buildKitManifestContractsText = File.ReadAllText(Path.Combine(coreContentContractsDirectory, "ArtifactContracts.cs"));
        AssertEx.True(
            buildKitManifestContractsText.Contains("BuildKitManifest", StringComparison.Ordinal)
            && buildKitManifestContractsText.Contains("BuildKitRuntimeRequirement", StringComparison.Ordinal),
            "BuildKit manifest and runtime requirement DTOs should remain engine-owned contracts.");

        string buildKitWorkbenchContractsPath = Path.Combine(runPresentationContractsDirectory, "BuildKitWorkbenchContracts.cs");
        AssertEx.True(
            File.Exists(buildKitWorkbenchContractsPath),
            "BuildKit workbench projection contracts should remain canonical under the owner-repo Chummer.Run.Contracts compatibility surface.");

        string hubCompatibilityContractsPath = Path.Combine(coreHubContractsDirectory, "HubProjectCompatibilityContracts.cs");
        AssertEx.True(
            File.Exists(hubCompatibilityContractsPath),
            "Hub compatibility matrix projections should remain canonical under the owner-repo Chummer.Run.Contracts compatibility surface.");

        string hubInstallPreviewContractsPath = Path.Combine(coreHubContractsDirectory, "HubProjectInstallPreviewContracts.cs");
        AssertEx.True(
            File.Exists(hubInstallPreviewContractsPath),
            "Hub install preview projections should remain canonical under the owner-repo Chummer.Run.Contracts compatibility surface.");

        string coreContentContractsText = string.Join(
            "\n",
            Directory.EnumerateFiles(coreContentContractsDirectory, "*.cs", SearchOption.TopDirectoryOnly).Select(File.ReadAllText));
        AssertEx.True(
            !coreContentContractsText.Contains("BuildKitWorkbenchSurfaceIds", StringComparison.Ordinal)
            && !coreContentContractsText.Contains("HubProjectCompatibilityMatrix", StringComparison.Ordinal)
            && !coreContentContractsText.Contains("HubProjectInstallPreviewReceipt", StringComparison.Ordinal),
            "Presentation and run-services compatibility projection DTOs must not leak into engine-owned content contracts.");

        string coreContractsAiDirectory = Path.Combine(coreContractsRoot, "AI");
        string coreContractsHubDirectory = Path.Combine(coreContractsRoot, "Hub");
        AssertEx.True(
            !Directory.Exists(coreContractsAiDirectory) && !Directory.Exists(coreContractsHubDirectory),
            "Engine-owned contracts must not reintroduce hosted AI/Hub source directories under Chummer.Contracts.");

        string[] coreContractsSourceFiles = Directory
            .EnumerateFiles(coreContractsRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsGeneratedOrBuildArtifact(path))
            .ToArray();
        string coreContractsSourceText = string.Join("\n", coreContractsSourceFiles.Select(File.ReadAllText));
        Regex hostedNamespaceRegex = new(
            @"\bnamespace\s+Chummer\.Contracts\.(AI|Hub|Media|Approval|Search)(?:\.|\s*(?:;|\{))",
            RegexOptions.CultureInvariant);
        AssertEx.True(
            !hostedNamespaceRegex.IsMatch(coreContractsSourceText),
            "Engine-owned contracts must not reintroduce hosted AI/Hub/media/approval/search namespaces under Chummer.Contracts.");

        string[] hostedContractSources = Directory
            .EnumerateFiles(runContractsRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => path.Contains($"{Path.DirectorySeparatorChar}AI{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || path.Contains($"{Path.DirectorySeparatorChar}Hub{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Concat(
                Directory.EnumerateFiles(coreContractsRoot, "*.cs", SearchOption.AllDirectories)
                    .Where(path => path.Contains($"{Path.DirectorySeparatorChar}Presentation{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            .ToArray();

        foreach (string hostedContractSource in hostedContractSources)
        {
            string fileName = Path.GetFileName(hostedContractSource);
            string[] duplicates = Directory.EnumerateFiles(repositoryRoot, fileName, SearchOption.AllDirectories)
                .Where(path => !IsGeneratedOrBuildArtifact(path))
                .Where(path => !string.Equals(path, hostedContractSource, StringComparison.Ordinal))
                .ToArray();

            AssertEx.True(
                duplicates.Length == 0,
                $"Canonical contract '{fileName}' was duplicated inside the core repo after owner-repo cutover: {string.Join(", ", duplicates.Select(path => Path.GetRelativePath(repositoryRoot, path)))}.");
        }

        string[] projectPaths = Directory.EnumerateFiles(repositoryRoot, "*.csproj", SearchOption.AllDirectories)
            .Where(path => !IsGeneratedOrBuildArtifact(path))
            .ToArray();
        string applicationRoot = Path.Combine(repositoryRoot, "Chummer.Application");
        string applicationProjectPath = Path.Combine(applicationRoot, "Chummer.Application.csproj");
        string browserInfrastructureRoot = Path.Combine(repositoryRoot, "Chummer.Infrastructure.Browser");
        string deletedRunServicesAiRoot = Path.Combine(repositoryRoot, "Chummer.RunServices.Contracts", "AI");
        string deletedRunServicesHubRoot = Path.Combine(repositoryRoot, "Chummer.RunServices.Contracts", "Hub");
        string runContractsAiSourceRoot = Path.Combine(repositoryRoot, "Chummer.Run.Contracts", "AI");
        string runContractsHubSourceRoot = Path.Combine(repositoryRoot, "Chummer.Run.Contracts", "Hub");
        HashSet<string> activeCoreProjectsAllowedToReferenceApplication =
        [
            "Chummer.Application",
            "Chummer.Infrastructure",
            "Chummer.Rulesets.Hosting",
            "Chummer.Rulesets.Sr4",
            "Chummer.Rulesets.Sr5",
            "Chummer.Rulesets.Sr6",
            "Chummer.CoreEngine.Tests"
        ];

        foreach (string projectPath in projectPaths)
        {
            string projectPathRelative = Path.GetRelativePath(repositoryRoot, projectPath).Replace('\\', '/');
            bool projectIsInActiveCoreSolution = normalizedCoreEngineSolutionText.Contains(projectPathRelative, StringComparison.Ordinal);
            string projectName = Path.GetFileNameWithoutExtension(projectPath);
            bool projectIsApplicationProject = projectName.Equals("Chummer.Application", StringComparison.Ordinal);
            ProjectItemInclude[] includeItems = ReadProjectItemIncludes(projectPath).ToArray();
            bool referencesApplicationProject = includeItems.Any(include =>
                include.ItemType.Equals("ProjectReference", StringComparison.Ordinal)
                && IncludeTargetsPath(include, applicationProjectPath, "/chummer.application/chummer.application.csproj"));
            bool directlyCompilesApplicationSources = includeItems.Any(include =>
                !include.ItemType.Equals("ProjectReference", StringComparison.Ordinal)
                && IncludeTargetsPath(include, applicationRoot, "/chummer.application/"));
            bool referencesDeletedRunServicesContractsSource = includeItems.Any(include =>
                IncludeTargetsPath(include, deletedRunServicesAiRoot, "/chummer.runservices.contracts/ai/")
                || IncludeTargetsPath(include, deletedRunServicesHubRoot, "/chummer.runservices.contracts/hub/"));
            bool directlyCompilesRunContractsSource = includeItems.Any(include =>
                !include.ItemType.Equals("ProjectReference", StringComparison.Ordinal)
                && (IncludeTargetsPath(include, runContractsAiSourceRoot, "/chummer.run.contracts/ai/")
                    || IncludeTargetsPath(include, runContractsHubSourceRoot, "/chummer.run.contracts/hub/")));
            bool couplesToBrowserInfrastructure = includeItems.Any(include =>
                IncludeTargetsPath(include, browserInfrastructureRoot, "/chummer.infrastructure.browser/"));
            AssertEx.True(
                !referencesDeletedRunServicesContractsSource,
                $"Project '{Path.GetRelativePath(repositoryRoot, projectPath)}' must not depend on deleted temporary contract project paths.");
            AssertEx.True(
                !directlyCompilesRunContractsSource,
                $"Project '{Path.GetRelativePath(repositoryRoot, projectPath)}' should consume canonical contracts via assembly reference, not by compiling individual AI/Hub source files directly.");
            if (projectIsInActiveCoreSolution)
            {
                AssertEx.True(
                    !couplesToBrowserInfrastructure,
                    $"Project '{Path.GetRelativePath(repositoryRoot, projectPath)}' must not directly reference browser infrastructure source paths while it remains in the active core engine solution boundary.");
                AssertEx.True(
                    !directlyCompilesApplicationSources || referencesApplicationProject || projectIsApplicationProject,
                    $"Project '{Path.GetRelativePath(repositoryRoot, projectPath)}' must consume Chummer.Application via project reference, not direct source includes.");
                AssertEx.True(
                    !referencesApplicationProject || activeCoreProjectsAllowedToReferenceApplication.Contains(projectName),
                    $"Project '{Path.GetRelativePath(repositoryRoot, projectPath)}' introduced unexpected Chummer.Application ownership coupling in the active core engine solution.");
            }
        }
    }

    private static IEnumerable<ProjectItemInclude> ReadProjectItemIncludes(string projectPath)
    {
        XDocument projectDocument = XDocument.Load(projectPath);
        string projectDirectory = Path.GetDirectoryName(projectPath)
            ?? throw new InvalidOperationException($"Unable to resolve project directory for '{projectPath}'.");
        Dictionary<string, string> propertyValues = ReadMsBuildPropertyValues(projectPath, projectDocument, projectDirectory);
        MsBuildDocumentContext[] importedContexts = ReadMsBuildDocuments(projectDocument, projectPath, propertyValues).ToArray();
        List<MsBuildDocumentContext> documentContexts = [.. importedContexts];
        HashSet<string> knownDocumentPaths = importedContexts
            .Select(context => Path.GetFullPath(context.DocumentPath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string directoryBuildPath in EnumerateDirectoryBuildItemFilePaths(projectDirectory))
        {
            string normalizedPath = Path.GetFullPath(directoryBuildPath);
            if (knownDocumentPaths.Contains(normalizedPath))
            {
                continue;
            }

            XDocument directoryBuildDocument = XDocument.Load(normalizedPath);
            string directoryBuildDirectory = Path.GetDirectoryName(normalizedPath)
                ?? throw new InvalidOperationException($"Unable to resolve MSBuild document directory for '{normalizedPath}'.");
            documentContexts.Add(new MsBuildDocumentContext(directoryBuildDocument, normalizedPath, directoryBuildDirectory));
            knownDocumentPaths.Add(normalizedPath);
        }

        Dictionary<string, List<string>> itemValues = ReadMsBuildItemValues(documentContexts, propertyValues);

        foreach (MsBuildDocumentContext context in documentContexts)
        {
            foreach (XElement element in context.Document.Descendants()
                         .Where(candidate => candidate.Parent?.Name.LocalName.Equals("ItemGroup", StringComparison.Ordinal) == true))
            {
                string itemType = element.Name.LocalName;
                if (!IsProjectItemPathCarrier(itemType))
                {
                    continue;
                }

                foreach (string attributeName in new[] { "Include", "Update", "Remove" })
                {
                    XAttribute? attribute = element.Attribute(attributeName);
                    if (attribute is null)
                    {
                        continue;
                    }

                    foreach (string includeValue in ExpandMsBuildItemValue(attribute.Value, propertyValues, itemValues))
                    {
                        string normalizedValue = NormalizePathValue(includeValue);
                        string? resolvedPath = TryResolveMsBuildPath(includeValue, context.DocumentDirectory, propertyValues, out string fullPath)
                            ? fullPath
                            : null;
                        yield return new ProjectItemInclude(itemType, attributeName, includeValue, normalizedValue, resolvedPath);
                    }
                }

                if (!itemType.Equals("Reference", StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (XElement metadataElement in element.Elements()
                             .Where(metadata => metadata.Name.LocalName.Equals("HintPath", StringComparison.Ordinal)))
                {
                    foreach (string includeValue in ExpandMsBuildItemValue(metadataElement.Value, propertyValues, itemValues))
                    {
                        string normalizedValue = NormalizePathValue(includeValue);
                        string? resolvedPath = TryResolveMsBuildPath(includeValue, context.DocumentDirectory, propertyValues, out string fullPath)
                            ? fullPath
                            : null;
                        yield return new ProjectItemInclude(itemType, "HintPath", includeValue, normalizedValue, resolvedPath);
                    }
                }
            }
        }
    }

    private static Dictionary<string, List<string>> ReadMsBuildItemValues(
        IEnumerable<MsBuildDocumentContext> documentContexts,
        IDictionary<string, string> propertyValues)
    {
        Dictionary<string, List<string>> itemValues = new(StringComparer.OrdinalIgnoreCase);

        foreach (MsBuildDocumentContext context in documentContexts)
        {
            foreach (XElement itemElement in context.Document.Descendants()
                         .Where(element => element.Parent?.Name.LocalName.Equals("ItemGroup", StringComparison.Ordinal) == true))
            {
                string itemType = itemElement.Name.LocalName;
                if (string.IsNullOrWhiteSpace(itemType))
                {
                    continue;
                }

                XAttribute? includeAttribute = itemElement.Attribute("Include");
                if (includeAttribute is null)
                {
                    continue;
                }

                foreach (string expandedValue in ExpandMsBuildItemValue(includeAttribute.Value, propertyValues, itemValues))
                {
                    if (string.IsNullOrWhiteSpace(expandedValue))
                    {
                        continue;
                    }

                    if (!itemValues.TryGetValue(itemType, out List<string>? values))
                    {
                        values = [];
                        itemValues[itemType] = values;
                    }

                    values.Add(expandedValue);
                }
            }
        }

        return itemValues;
    }

    private static IEnumerable<MsBuildDocumentContext> ReadMsBuildDocuments(
        XDocument rootDocument,
        string rootDocumentPath,
        IDictionary<string, string> propertyValues)
    {
        HashSet<string> visitedDocuments = new(StringComparer.OrdinalIgnoreCase);
        foreach (MsBuildDocumentContext context in EnumerateMsBuildDocuments(rootDocument, rootDocumentPath, propertyValues, visitedDocuments))
        {
            yield return context;
        }
    }

    private static IEnumerable<MsBuildDocumentContext> EnumerateMsBuildDocuments(
        XDocument document,
        string documentPath,
        IDictionary<string, string> propertyValues,
        ISet<string> visitedDocuments)
    {
        string normalizedPath = Path.GetFullPath(documentPath);
        if (!visitedDocuments.Add(normalizedPath))
        {
            yield break;
        }

        string documentDirectory = Path.GetDirectoryName(normalizedPath)
            ?? throw new InvalidOperationException($"Unable to resolve MSBuild document directory for '{normalizedPath}'.");
        yield return new MsBuildDocumentContext(document, normalizedPath, documentDirectory);

        foreach (XElement child in document.Root?.Elements() ?? [])
        {
            if (!child.Name.LocalName.Equals("Import", StringComparison.Ordinal))
            {
                continue;
            }

            XAttribute? projectAttribute = child.Attribute("Project");
            if (projectAttribute is null)
            {
                continue;
            }

            string importedPathToken = ExpandMsBuildProperties(projectAttribute.Value, propertyValues);
            if (importedPathToken.Contains("$(", StringComparison.Ordinal))
            {
                continue;
            }

            string importedPath = ResolveMsBuildPath(importedPathToken, documentDirectory);
            if (!File.Exists(importedPath))
            {
                continue;
            }

            XDocument importedDocument = XDocument.Load(importedPath);
            foreach (MsBuildDocumentContext importedContext in EnumerateMsBuildDocuments(importedDocument, importedPath, propertyValues, visitedDocuments))
            {
                yield return importedContext;
            }
        }
    }

    private static Dictionary<string, string> ReadMsBuildPropertyValues(string projectPath, XDocument projectDocument, string projectDirectory)
    {
        Dictionary<string, string> propertyValues = new(StringComparer.OrdinalIgnoreCase)
        {
            ["MSBuildProjectDirectory"] = NormalizePathValue(projectDirectory),
            ["MSBuildThisFileDirectory"] = NormalizePathValue(projectDirectory).TrimEnd('/') + "/"
        };
        HashSet<string> visitedPropertyFiles = new(StringComparer.OrdinalIgnoreCase);

        foreach (string directoryBuildPropsPath in EnumerateDirectoryBuildPropsPaths(projectDirectory))
        {
            MergeMsBuildPropertyFile(directoryBuildPropsPath, propertyValues, visitedPropertyFiles);
        }

        MergeDocumentProperties(projectDocument, projectPath, propertyValues, visitedPropertyFiles);
        return propertyValues;
    }

    private static bool IsProjectItemPathCarrier(string itemType)
    {
        return itemType.Equals("ProjectReference", StringComparison.Ordinal)
            || itemType.Equals("Reference", StringComparison.Ordinal)
            || itemType.Equals("Compile", StringComparison.Ordinal)
            || itemType.Equals("None", StringComparison.Ordinal)
            || itemType.Equals("Content", StringComparison.Ordinal)
            || itemType.Equals("EmbeddedResource", StringComparison.Ordinal)
            || itemType.Equals("AdditionalFiles", StringComparison.Ordinal)
            || itemType.Equals("Page", StringComparison.Ordinal)
            || itemType.Equals("Resource", StringComparison.Ordinal);
    }

    private static IEnumerable<string> SplitMsBuildItemValue(string value)
    {
        foreach (string token in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!string.IsNullOrWhiteSpace(token))
            {
                yield return token;
            }
        }
    }

    private static IEnumerable<string> ExpandMsBuildItemValue(
        string value,
        IDictionary<string, string> propertyValues,
        IDictionary<string, List<string>> itemValues)
    {
        string expanded = ExpandMsBuildProperties(value, propertyValues);
        for (int i = 0; i < 16; i++)
        {
            string replaced = Regex.Replace(
                expanded,
                @"@\(([A-Za-z0-9_.\-]+)\)",
                match => itemValues.TryGetValue(match.Groups[1].Value, out List<string>? values)
                    ? string.Join(';', values)
                    : match.Value,
                RegexOptions.CultureInvariant);
            if (string.Equals(replaced, expanded, StringComparison.Ordinal))
            {
                break;
            }

            expanded = replaced;
        }

        return SplitMsBuildItemValue(expanded)
            .Select(NormalizePathValue)
            .Where(token => !string.IsNullOrWhiteSpace(token));
    }

    private static string NormalizePathValue(string value)
    {
        return value.Trim().Replace('\\', '/');
    }

    private static bool TryResolveMsBuildPath(
        string rawValue,
        string projectDirectory,
        IDictionary<string, string> propertyValues,
        out string fullPath)
    {
        string normalized = ExpandMsBuildProperties(NormalizePathValue(rawValue), propertyValues);

        if (normalized.Contains("$(", StringComparison.Ordinal))
        {
            fullPath = string.Empty;
            return false;
        }

        try
        {
            string candidate = normalized.Replace('/', Path.DirectorySeparatorChar);
            string resolved = Path.IsPathRooted(candidate)
                ? Path.GetFullPath(candidate)
                : Path.GetFullPath(Path.Combine(projectDirectory, candidate));
            fullPath = resolved;
            return true;
        }
        catch (Exception)
        {
            fullPath = string.Empty;
            return false;
        }
    }

    private static IEnumerable<string> EnumerateDirectoryBuildPropsPaths(string projectDirectory)
    {
        return EnumerateDirectoryBuildFilePaths(projectDirectory, "Directory.Build.props");
    }

    private static IEnumerable<string> EnumerateDirectoryBuildItemFilePaths(string projectDirectory)
    {
        foreach (string propsPath in EnumerateDirectoryBuildFilePaths(projectDirectory, "Directory.Build.props"))
        {
            yield return propsPath;
        }

        foreach (string targetsPath in EnumerateDirectoryBuildFilePaths(projectDirectory, "Directory.Build.targets"))
        {
            yield return targetsPath;
        }
    }

    private static IEnumerable<string> EnumerateDirectoryBuildFilePaths(string projectDirectory, string fileName)
    {
        Stack<string> paths = new();
        DirectoryInfo? cursor = new(projectDirectory);
        while (cursor is not null)
        {
            string candidate = Path.Combine(cursor.FullName, fileName);
            if (File.Exists(candidate))
            {
                paths.Push(candidate);
            }

            cursor = cursor.Parent;
        }

        while (paths.Count > 0)
        {
            yield return paths.Pop();
        }
    }

    private static void MergeMsBuildPropertyFile(
        string propertyFilePath,
        IDictionary<string, string> propertyValues,
        ISet<string> visitedPropertyFiles)
    {
        string normalizedPath = Path.GetFullPath(propertyFilePath);
        if (!visitedPropertyFiles.Add(normalizedPath))
        {
            return;
        }

        if (!File.Exists(normalizedPath))
        {
            return;
        }

        XDocument document = XDocument.Load(normalizedPath);
        MergeDocumentProperties(document, normalizedPath, propertyValues, visitedPropertyFiles);
    }

    private static void MergeDocumentProperties(
        XDocument document,
        string documentPath,
        IDictionary<string, string> propertyValues,
        ISet<string> visitedPropertyFiles)
    {
        string documentDirectory = Path.GetDirectoryName(documentPath)
            ?? throw new InvalidOperationException($"Unable to resolve MSBuild document directory for '{documentPath}'.");
        bool hadProjectDirectory = propertyValues.TryGetValue("MSBuildProjectDirectory", out string? previousProjectDirectory);
        bool hadThisFileDirectory = propertyValues.TryGetValue("MSBuildThisFileDirectory", out string? previousThisFileDirectory);
        propertyValues["MSBuildProjectDirectory"] = NormalizePathValue(documentDirectory);
        propertyValues["MSBuildThisFileDirectory"] = NormalizePathValue(documentDirectory).TrimEnd('/') + "/";

        try
        {
            IEnumerable<XElement> childElements = document.Root?.Elements() ?? [];
            foreach (XElement child in childElements)
            {
                if (child.Name.LocalName.Equals("Import", StringComparison.Ordinal))
                {
                    XAttribute? projectAttribute = child.Attribute("Project");
                    if (projectAttribute is null)
                    {
                        continue;
                    }

                    string importedPathToken = ExpandMsBuildProperties(projectAttribute.Value, propertyValues);
                    if (importedPathToken.Contains("$(", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string importedPath = ResolveMsBuildPath(importedPathToken, documentDirectory);
                    MergeMsBuildPropertyFile(importedPath, propertyValues, visitedPropertyFiles);
                    continue;
                }

                if (!child.Name.LocalName.Equals("PropertyGroup", StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (XElement property in child.Elements())
                {
                    if (property.HasElements)
                    {
                        continue;
                    }

                    string propertyName = property.Name.LocalName;
                    if (string.IsNullOrWhiteSpace(propertyName))
                    {
                        continue;
                    }

                    string expandedValue = ExpandMsBuildProperties(property.Value, propertyValues);
                    propertyValues[propertyName] = expandedValue;
                }
            }
        }
        finally
        {
            if (hadProjectDirectory && previousProjectDirectory is not null)
            {
                propertyValues["MSBuildProjectDirectory"] = previousProjectDirectory;
            }
            else
            {
                propertyValues.Remove("MSBuildProjectDirectory");
            }

            if (hadThisFileDirectory && previousThisFileDirectory is not null)
            {
                propertyValues["MSBuildThisFileDirectory"] = previousThisFileDirectory;
            }
            else
            {
                propertyValues.Remove("MSBuildThisFileDirectory");
            }
        }
    }

    private static string ResolveMsBuildPath(string token, string relativeToDirectory)
    {
        string candidate = NormalizePathValue(token).Replace('/', Path.DirectorySeparatorChar);
        return Path.IsPathRooted(candidate)
            ? Path.GetFullPath(candidate)
            : Path.GetFullPath(Path.Combine(relativeToDirectory, candidate));
    }

    private static string ExpandMsBuildProperties(string text, IDictionary<string, string> propertyValues)
    {
        string expanded = NormalizePathValue(text);
        for (int i = 0; i < 16; i++)
        {
            string replaced = Regex.Replace(
                expanded,
                @"\$\(([A-Za-z0-9_.\-]+)\)",
                match => propertyValues.TryGetValue(match.Groups[1].Value, out string? value) ? value : match.Value,
                RegexOptions.CultureInvariant);
            if (string.Equals(replaced, expanded, StringComparison.Ordinal))
            {
                break;
            }

            expanded = replaced;
        }

        return expanded;
    }

    private static bool IncludeTargetsPath(ProjectItemInclude include, string expectedPath, string normalizedToken)
    {
        if (!string.IsNullOrWhiteSpace(include.ResolvedPath) && PathMatchesOrIsChildOf(include.ResolvedPath!, expectedPath))
        {
            return true;
        }

        string normalizedInclude = include.NormalizedValue.ToLowerInvariant();
        string token = normalizedToken.ToLowerInvariant();
        return normalizedInclude.Contains(token, StringComparison.Ordinal);
    }

    private static bool PathMatchesOrIsChildOf(string candidatePath, string parentPath)
    {
        string normalizedCandidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string normalizedParent = Path.GetFullPath(parentPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(normalizedCandidate, normalizedParent, StringComparison.OrdinalIgnoreCase)
            || normalizedCandidate.StartsWith(normalizedParent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static void GuardrailPathMatchingResolvesPropertyIndirection()
    {
        string temporaryRoot = Path.Combine(Path.GetTempPath(), $"chummer-wl107-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryRoot);
        try
        {
            string appRoot = Path.Combine(temporaryRoot, "Chummer.Application");
            string appProjectPath = Path.Combine(appRoot, "Chummer.Application.csproj");
            string browserRoot = Path.Combine(temporaryRoot, "Chummer.Infrastructure.Browser");
            string browserProjectPath = Path.Combine(browserRoot, "Chummer.Infrastructure.Browser.csproj");
            Directory.CreateDirectory(appRoot);
            Directory.CreateDirectory(browserRoot);
            File.WriteAllText(appProjectPath, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            File.WriteAllText(browserProjectPath, "<Project Sdk=\"Microsoft.NET.Sdk\" />");

            string projectPath = Path.Combine(temporaryRoot, "GuardrailProbe.csproj");
            File.WriteAllText(
                projectPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <CoreAppRoot>$(MSBuildProjectDirectory)/Chummer.Application</CoreAppRoot>
                    <BrowserInfraProj>$(MSBuildProjectDirectory)/Chummer.Infrastructure.Browser/Chummer.Infrastructure.Browser.csproj</BrowserInfraProj>
                  </PropertyGroup>
                  <ItemGroup>
                    <Compile Include="$(CoreAppRoot)/**/*.cs" />
                    <ProjectReference Include="$(CoreAppRoot)/Chummer.Application.csproj" />
                    <ProjectReference Include="$(BrowserInfraProj)" />
                  </ItemGroup>
                </Project>
                """);

            ProjectItemInclude[] includeItems = ReadProjectItemIncludes(projectPath).ToArray();
            bool couplesToApplicationSources = includeItems.Any(include =>
                !include.ItemType.Equals("ProjectReference", StringComparison.Ordinal)
                && IncludeTargetsPath(include, appRoot, "/chummer.application/"));
            bool referencesApplicationProject = includeItems.Any(include =>
                include.ItemType.Equals("ProjectReference", StringComparison.Ordinal)
                && IncludeTargetsPath(include, appProjectPath, "/chummer.application/chummer.application.csproj"));
            bool couplesToBrowserInfrastructure = includeItems.Any(include =>
                include.ItemType.Equals("ProjectReference", StringComparison.Ordinal)
                && IncludeTargetsPath(include, browserProjectPath, "/chummer.infrastructure.browser/chummer.infrastructure.browser.csproj"));

            AssertEx.True(couplesToApplicationSources, "Property-indirected compile includes should still match Chummer.Application source guardrails.");
            AssertEx.True(referencesApplicationProject, "Property-indirected project references should still match Chummer.Application project guardrails.");
            AssertEx.True(couplesToBrowserInfrastructure, "Property-indirected project references should still match browser infrastructure guardrails.");
        }
        finally
        {
            if (Directory.Exists(temporaryRoot))
            {
                Directory.Delete(temporaryRoot, recursive: true);
            }
        }
    }

    private static void GuardrailPathMatchingResolvesItemAndImportedIndirection()
    {
        string temporaryRoot = Path.Combine(Path.GetTempPath(), $"chummer-wl107-item-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryRoot);
        try
        {
            string appRoot = Path.Combine(temporaryRoot, "Chummer.Application");
            string appProjectPath = Path.Combine(appRoot, "Chummer.Application.csproj");
            string browserRoot = Path.Combine(temporaryRoot, "Chummer.Infrastructure.Browser");
            string browserProjectPath = Path.Combine(browserRoot, "Chummer.Infrastructure.Browser.csproj");
            Directory.CreateDirectory(appRoot);
            Directory.CreateDirectory(browserRoot);
            File.WriteAllText(appProjectPath, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            File.WriteAllText(browserProjectPath, "<Project Sdk=\"Microsoft.NET.Sdk\" />");

            string importedPropsPath = Path.Combine(temporaryRoot, "guardrail.props");
            File.WriteAllText(
                importedPropsPath,
                """
                <Project>
                  <PropertyGroup>
                    <ImportedBrowserProj>$(MSBuildProjectDirectory)/Chummer.Infrastructure.Browser/Chummer.Infrastructure.Browser.csproj</ImportedBrowserProj>
                  </PropertyGroup>
                  <ItemGroup>
                    <ImportedAppSources Include="$(MSBuildProjectDirectory)/Chummer.Application/**/*.cs" />
                  </ItemGroup>
                </Project>
                """);

            string projectPath = Path.Combine(temporaryRoot, "GuardrailItemProbe.csproj");
            File.WriteAllText(
                projectPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <Import Project="guardrail.props" />
                  <ItemGroup>
                    <Compile Include="@(ImportedAppSources)" />
                    <ProjectReference Include="$(MSBuildProjectDirectory)/Chummer.Application/Chummer.Application.csproj" />
                    <ProjectReference Include="$(ImportedBrowserProj)" />
                  </ItemGroup>
                </Project>
                """);

            ProjectItemInclude[] includeItems = ReadProjectItemIncludes(projectPath).ToArray();
            bool couplesToApplicationSources = includeItems.Any(include =>
                !include.ItemType.Equals("ProjectReference", StringComparison.Ordinal)
                && IncludeTargetsPath(include, appRoot, "/chummer.application/"));
            bool referencesApplicationProject = includeItems.Any(include =>
                include.ItemType.Equals("ProjectReference", StringComparison.Ordinal)
                && IncludeTargetsPath(include, appProjectPath, "/chummer.application/chummer.application.csproj"));
            bool couplesToBrowserInfrastructure = includeItems.Any(include =>
                include.ItemType.Equals("ProjectReference", StringComparison.Ordinal)
                && IncludeTargetsPath(include, browserProjectPath, "/chummer.infrastructure.browser/chummer.infrastructure.browser.csproj"));

            AssertEx.True(couplesToApplicationSources, "Item-list-indirected compile includes should still match Chummer.Application source guardrails.");
            AssertEx.True(referencesApplicationProject, "Direct Chummer.Application project references should continue matching guardrails.");
            AssertEx.True(couplesToBrowserInfrastructure, "Imported-property browser project references should still match browser infrastructure guardrails.");
        }
        finally
        {
            if (Directory.Exists(temporaryRoot))
            {
                Directory.Delete(temporaryRoot, recursive: true);
            }
        }
    }

    private static void GuardrailPathMatchingResolvesReferenceHintPathCoupling()
    {
        string temporaryRoot = Path.Combine(Path.GetTempPath(), $"chummer-wl107-reference-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryRoot);
        try
        {
            string appBinaryPath = Path.Combine(temporaryRoot, "Chummer.Application", "bin", "Debug", "net8.0", "Chummer.Application.dll");
            string browserBinaryPath = Path.Combine(temporaryRoot, "Chummer.Infrastructure.Browser", "bin", "Debug", "net8.0", "Chummer.Infrastructure.Browser.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(appBinaryPath)!);
            Directory.CreateDirectory(Path.GetDirectoryName(browserBinaryPath)!);
            File.WriteAllText(appBinaryPath, "stub");
            File.WriteAllText(browserBinaryPath, "stub");

            string projectPath = Path.Combine(temporaryRoot, "GuardrailReferenceProbe.csproj");
            File.WriteAllText(
                projectPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <AppBinRoot>$(MSBuildProjectDirectory)/Chummer.Application/bin/Debug/net8.0</AppBinRoot>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="Chummer.Application">
                      <HintPath>$(AppBinRoot)/Chummer.Application.dll</HintPath>
                    </Reference>
                    <Reference Include="Chummer.Infrastructure.Browser">
                      <HintPath>$(MSBuildProjectDirectory)/Chummer.Infrastructure.Browser/bin/Debug/net8.0/Chummer.Infrastructure.Browser.dll</HintPath>
                    </Reference>
                  </ItemGroup>
                </Project>
                """);

            ProjectItemInclude[] includeItems = ReadProjectItemIncludes(projectPath).ToArray();
            bool couplesToApplicationBinary = includeItems.Any(include =>
                include.ItemType.Equals("Reference", StringComparison.Ordinal)
                && include.AttributeName.Equals("HintPath", StringComparison.Ordinal)
                && IncludeTargetsPath(include, appBinaryPath, "/chummer.application/"));
            bool couplesToBrowserBinary = includeItems.Any(include =>
                include.ItemType.Equals("Reference", StringComparison.Ordinal)
                && include.AttributeName.Equals("HintPath", StringComparison.Ordinal)
                && IncludeTargetsPath(include, browserBinaryPath, "/chummer.infrastructure.browser/"));

            AssertEx.True(couplesToApplicationBinary, "Reference HintPath indirection should match Chummer.Application coupling guardrails.");
            AssertEx.True(couplesToBrowserBinary, "Reference HintPath indirection should match browser infrastructure coupling guardrails.");
        }
        finally
        {
            if (Directory.Exists(temporaryRoot))
            {
                Directory.Delete(temporaryRoot, recursive: true);
            }
        }
    }

    private static void GuardrailPathMatchingResolvesDirectoryBuildItemIndirection()
    {
        string temporaryRoot = Path.Combine(Path.GetTempPath(), $"chummer-wl107-directory-build-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryRoot);
        try
        {
            string appRoot = Path.Combine(temporaryRoot, "Chummer.Application");
            string appProjectPath = Path.Combine(appRoot, "Chummer.Application.csproj");
            string browserRoot = Path.Combine(temporaryRoot, "Chummer.Infrastructure.Browser");
            string browserProjectPath = Path.Combine(browserRoot, "Chummer.Infrastructure.Browser.csproj");
            Directory.CreateDirectory(appRoot);
            Directory.CreateDirectory(browserRoot);
            File.WriteAllText(appProjectPath, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            File.WriteAllText(browserProjectPath, "<Project Sdk=\"Microsoft.NET.Sdk\" />");

            string directoryBuildPropsPath = Path.Combine(temporaryRoot, "Directory.Build.props");
            File.WriteAllText(
                directoryBuildPropsPath,
                """
                <Project>
                  <ItemGroup>
                    <InjectedAppSources Include="$(MSBuildProjectDirectory)/Chummer.Application/**/*.cs" />
                  </ItemGroup>
                </Project>
                """);

            string directoryBuildTargetsPath = Path.Combine(temporaryRoot, "Directory.Build.targets");
            File.WriteAllText(
                directoryBuildTargetsPath,
                """
                <Project>
                  <ItemGroup>
                    <InjectedBrowserProjects Include="$(MSBuildProjectDirectory)/Chummer.Infrastructure.Browser/Chummer.Infrastructure.Browser.csproj" />
                  </ItemGroup>
                </Project>
                """);

            string projectPath = Path.Combine(temporaryRoot, "GuardrailDirectoryBuildProbe.csproj");
            File.WriteAllText(
                projectPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <Compile Include="@(InjectedAppSources)" />
                    <ProjectReference Include="$(MSBuildProjectDirectory)/Chummer.Application/Chummer.Application.csproj" />
                    <ProjectReference Include="@(InjectedBrowserProjects)" />
                  </ItemGroup>
                </Project>
                """);

            ProjectItemInclude[] includeItems = ReadProjectItemIncludes(projectPath).ToArray();
            bool couplesToApplicationSources = includeItems.Any(include =>
                !include.ItemType.Equals("ProjectReference", StringComparison.Ordinal)
                && IncludeTargetsPath(include, appRoot, "/chummer.application/"));
            bool referencesApplicationProject = includeItems.Any(include =>
                include.ItemType.Equals("ProjectReference", StringComparison.Ordinal)
                && IncludeTargetsPath(include, appProjectPath, "/chummer.application/chummer.application.csproj"));
            bool couplesToBrowserInfrastructure = includeItems.Any(include =>
                include.ItemType.Equals("ProjectReference", StringComparison.Ordinal)
                && IncludeTargetsPath(include, browserProjectPath, "/chummer.infrastructure.browser/chummer.infrastructure.browser.csproj"));

            AssertEx.True(couplesToApplicationSources, "Directory.Build item indirection should match Chummer.Application source guardrails.");
            AssertEx.True(referencesApplicationProject, "Direct Chummer.Application project references should continue matching guardrails.");
            AssertEx.True(couplesToBrowserInfrastructure, "Directory.Build item indirection should match browser infrastructure guardrails.");
        }
        finally
        {
            if (Directory.Exists(temporaryRoot))
            {
                Directory.Delete(temporaryRoot, recursive: true);
            }
        }
    }

    private static void HardeningBacklogStaysMilestoneMapped()
    {
        string repoRoot = GetRepositoryRoot();
        string worklistText = File.ReadAllText(Path.Combine(repoRoot, "WORKLIST.md"));
        string queuePath = Path.Combine(repoRoot, ".codex-studio", "published", "QUEUE.generated.yaml");
        string queueText = File.Exists(queuePath) ? File.ReadAllText(queuePath) : string.Empty;
        string projectMilestonesText = File.ReadAllText(Path.Combine(repoRoot, ".codex-design", "repo", "PROJECT_MILESTONES.yaml"));

        AssertEx.True(
            worklistText.Contains("WL-068", StringComparison.Ordinal)
            && worklistText.Contains("Milestone A6: contract hardening", StringComparison.Ordinal)
            && worklistText.Contains("WL-073", StringComparison.Ordinal)
            && worklistText.Contains("A6.1 canonicalize runtime install and BuildKit DTO ownership", StringComparison.Ordinal)
            && worklistText.Contains("WL-074", StringComparison.Ordinal)
            && worklistText.Contains("A6.2 add normalization fixtures for runtime install, BuildKit, and runtime compatibility DTOs", StringComparison.Ordinal)
            && worklistText.Contains("WL-075", StringComparison.Ordinal)
            && worklistText.Contains("A6.3 harden session/runtime compatibility projection seams", StringComparison.Ordinal)
            && worklistText.Contains("WL-069", StringComparison.Ordinal)
            && worklistText.Contains("Milestone A7: Structured Explain API hardening", StringComparison.Ordinal)
            && worklistText.Contains("WL-076", StringComparison.Ordinal)
            && worklistText.Contains("A7.1 expose keyed disabled-reason payloads across explainable selection/filter surfaces", StringComparison.Ordinal)
            && worklistText.Contains("WL-077", StringComparison.Ordinal)
            && worklistText.Contains("A7.2 lock explain provenance and evidence envelopes", StringComparison.Ordinal)
            && worklistText.Contains("WL-078", StringComparison.Ordinal)
            && worklistText.Contains("A7.3 add before/after runtime diff explain fixtures", StringComparison.Ordinal)
            && worklistText.Contains("WL-070", StringComparison.Ordinal)
            && worklistText.Contains("Milestone A8: Runtime/RulePack determinism hardening", StringComparison.Ordinal)
            && worklistText.Contains("WL-079", StringComparison.Ordinal)
            && worklistText.Contains("A8.1 harden runtime fingerprint byte-stability across ordering variance", StringComparison.Ordinal)
            && worklistText.Contains("WL-080", StringComparison.Ordinal)
            && worklistText.Contains("A8.2 add compile-order and provider-binding determinism tests", StringComparison.Ordinal)
            && worklistText.Contains("WL-081", StringComparison.Ordinal)
            && worklistText.Contains("A8.3 harden RulePack dependency resolution ordering", StringComparison.Ordinal)
            && worklistText.Contains("WL-071", StringComparison.Ordinal)
            && worklistText.Contains("Milestone A9: backend integration primitives", StringComparison.Ordinal)
            && worklistText.Contains("WL-082", StringComparison.Ordinal)
            && worklistText.Contains("A9.1 add journal/ledger timeline projection primitives", StringComparison.Ordinal)
            && worklistText.Contains("WL-083", StringComparison.Ordinal)
            && worklistText.Contains("A9.2 add validation summary and failure-envelope primitives", StringComparison.Ordinal)
            && worklistText.Contains("WL-084", StringComparison.Ordinal)
            && worklistText.Contains("A9.3 add explain-hook composition seam for backend integrations", StringComparison.Ordinal)
            && worklistText.Contains("WL-072", StringComparison.Ordinal)
            && worklistText.Contains("delete temporary contract source projects after package cutover", StringComparison.Ordinal)
            && worklistText.Contains("temporary source-project roots stay deleted", StringComparison.Ordinal)
            && worklistText.Contains("WL-089", StringComparison.Ordinal)
            && worklistText.Contains("A0.5.4 follow-through", StringComparison.Ordinal)
            && worklistText.Contains("| WL-089 | done |", StringComparison.Ordinal)
            && worklistText.Contains("presentation-contract authority closure runnable", StringComparison.Ordinal)
            && worklistText.Contains("WL-090", StringComparison.Ordinal)
            && worklistText.Contains("A0.5.5 follow-through", StringComparison.Ordinal)
            && worklistText.Contains("| WL-090 | done |", StringComparison.Ordinal)
            && worklistText.Contains("run-service contract authority closure runnable", StringComparison.Ordinal)
            && worklistText.Contains("WL-091", StringComparison.Ordinal)
            && worklistText.Contains("A0.5.6 follow-through", StringComparison.Ordinal)
            && worklistText.Contains("| WL-091 | done |", StringComparison.Ordinal)
            && worklistText.Contains("browser infrastructure authority closure runnable", StringComparison.Ordinal),
            "Worklist backlog should keep remaining hardening and integration scope decomposed into executable milestones.");
        AssertEx.True(
            projectMilestonesText.Contains("id: A6", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A7", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A8", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A9", StringComparison.Ordinal),
            "Project milestone registry should explicitly cover the remaining hardening and integration scope.");
        if (!string.IsNullOrEmpty(queueText))
        {
            AssertEx.True(
                !queueText.Contains("Remaining hardening and integration work is still tracked as coarse queue slices rather than milestone-mapped task coverage", StringComparison.Ordinal),
                "Published queue overlay should not regress back to the coarse hardening/integration queue slice.");
            AssertEx.True(
                !queueText.Contains("Cross-repo contract reset work is not yet represented as explicit core milestones", StringComparison.Ordinal),
                "Published queue overlay should keep cross-repo contract reset follow-through mapped to explicit executable milestones.");
            AssertEx.True(
                !queueText.Contains("Milestones A6-A9", StringComparison.Ordinal)
                && !queueText.Contains("A6.1-A6.3", StringComparison.Ordinal)
                && !queueText.Contains("A7.1-A7.3", StringComparison.Ordinal)
                && !queueText.Contains("A8.1-A8.3", StringComparison.Ordinal)
                && !queueText.Contains("A9.1-A9.3", StringComparison.Ordinal)
                && !queueText.Contains("Milestone `A0.5`", StringComparison.Ordinal)
                && !queueText.Contains("Milestone `A0.5.4`", StringComparison.Ordinal)
                && !queueText.Contains("Milestone `A0.5.5`", StringComparison.Ordinal)
                && !queueText.Contains("Milestone `A0.5.6`", StringComparison.Ordinal)
                && !queueText.Contains("`WL-095`", StringComparison.Ordinal),
                "Published queue overlay should stay clear of already-completed milestone slices once closure is verifier-guarded.");
        }
        AssertEx.True(
            projectMilestonesText.Contains(
                "id: A0.5.4\n        worklist: WL-089\n        title: Keep presentation-contract authority closure runnable through package-only cutover acceptance\n        status: done",
                StringComparison.Ordinal),
            "Project milestone registry should keep A0.5.4/WL-089 marked done once presentation-contract authority closure is verifier-guarded.");
        AssertEx.True(
            projectMilestonesText.Contains(
                "id: A0.5.5\n        worklist: WL-090\n        title: Keep run-service contract authority closure runnable through hosted package cutover acceptance\n        status: done",
                StringComparison.Ordinal),
            "Project milestone registry should keep A0.5.5/WL-090 marked done once run-service contract authority closure is verifier-guarded.");
        AssertEx.True(
            projectMilestonesText.Contains(
                "id: A0.5.6\n        worklist: WL-091\n        title: Keep browser infrastructure authority closure runnable through presentation ownership anchoring\n        status: done",
                StringComparison.Ordinal),
            "Project milestone registry should keep A0.5.6/WL-091 marked done once browser infrastructure quarantine is verifier-guarded.");
        AssertEx.True(
            projectMilestonesText.Contains(
                "id: A0.5.9\n        worklist: WL-095\n        title: Execute presentation-contract extraction out of engine-owned canonical package\n        status: done",
                StringComparison.Ordinal),
            "Project milestone registry should keep A0.5.9/WL-095 marked done after presentation-contract extraction leaves Chummer.Contracts.");
        AssertEx.True(
            projectMilestonesText.Contains("milestone_coverage_complete: true", StringComparison.Ordinal)
            && projectMilestonesText.Contains("A0.5", StringComparison.Ordinal)
            && projectMilestonesText.Contains("WL-072", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A0.5.4", StringComparison.Ordinal)
            && projectMilestonesText.Contains("worklist: WL-089", StringComparison.Ordinal)
            && projectMilestonesText.Contains("presentation-contract authority closure runnable", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A0.5.5", StringComparison.Ordinal)
            && projectMilestonesText.Contains("worklist: WL-090", StringComparison.Ordinal)
            && projectMilestonesText.Contains("run-service contract authority closure runnable", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A0.5.6", StringComparison.Ordinal)
            && projectMilestonesText.Contains("worklist: WL-091", StringComparison.Ordinal)
            && projectMilestonesText.Contains("browser infrastructure authority closure runnable", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A0.5.9", StringComparison.Ordinal)
            && projectMilestonesText.Contains("worklist: WL-095", StringComparison.Ordinal)
            && projectMilestonesText.Contains("presentation-contract extraction", StringComparison.Ordinal)
            && projectMilestonesText.Contains("Future drift on temporary project deletion, presentation contract ownership, hosted contract ownership, and browser infrastructure quarantine is now guarded", StringComparison.Ordinal)
            && projectMilestonesText.Contains("candidate `4` queue exhaustion with uncovered scope and candidate `4317` uncovered non-engine authority surfaces", StringComparison.Ordinal)
            && projectMilestonesText.Contains("A6", StringComparison.Ordinal)
            && projectMilestonesText.Contains("work_items:", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A6.1", StringComparison.Ordinal)
            && projectMilestonesText.Contains("worklist: WL-073", StringComparison.Ordinal)
            && projectMilestonesText.Contains("status: done", StringComparison.Ordinal)
            && projectMilestonesText.Contains("A6.1 locked canonical ownership line", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A6.2", StringComparison.Ordinal)
            && projectMilestonesText.Contains("worklist: WL-074", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A6.3", StringComparison.Ordinal)
            && projectMilestonesText.Contains("worklist: WL-075", StringComparison.Ordinal)
            && projectMilestonesText.Contains("A7", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A7.1", StringComparison.Ordinal)
            && projectMilestonesText.Contains("worklist: WL-076", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A7.2", StringComparison.Ordinal)
            && projectMilestonesText.Contains("worklist: WL-077", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A7.3", StringComparison.Ordinal)
            && projectMilestonesText.Contains("worklist: WL-078", StringComparison.Ordinal)
            && projectMilestonesText.Contains("A8", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A8.1", StringComparison.Ordinal)
            && projectMilestonesText.Contains("worklist: WL-079", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A8.2", StringComparison.Ordinal)
            && projectMilestonesText.Contains("worklist: WL-080", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A8.3", StringComparison.Ordinal)
            && projectMilestonesText.Contains("worklist: WL-081", StringComparison.Ordinal)
            && projectMilestonesText.Contains("A9", StringComparison.Ordinal),
            "Project milestone registry should map the A0 follow-through and remaining A6-A9 work explicitly.");
        AssertEx.True(
            projectMilestonesText.Contains("id: A9.1", StringComparison.Ordinal)
            && projectMilestonesText.Contains("worklist: WL-082", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A9.2", StringComparison.Ordinal)
            && projectMilestonesText.Contains("worklist: WL-083", StringComparison.Ordinal)
            && projectMilestonesText.Contains("id: A9.3", StringComparison.Ordinal)
            && projectMilestonesText.Contains("worklist: WL-084", StringComparison.Ordinal),
            "Project milestone registry should map the A0 follow-through and remaining A6-A9 work explicitly.");
    }

    private static void DesignMirrorVerificationStaysClosedWhenMirrorIsCurrent()
    {
        string repoRoot = GetRepositoryRoot();
        string queuePath = Path.Combine(repoRoot, ".codex-studio", "published", "QUEUE.generated.yaml");
        string queueText = File.ReadAllText(queuePath);

        AssertEx.True(
            !queueText.Contains("audit-task-11707", StringComparison.Ordinal)
            && !queueText.Contains("project.design_mirror_missing_or_stale", StringComparison.Ordinal),
            "Mirror-drift queue rows should clear once the local design mirror matches canon.");

        ProcessStartInfo startInfo = new("python3", "scripts/ai/verify_design_mirror.py")
        {
            WorkingDirectory = repoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start design-mirror verifier.");
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();

        AssertEx.True(
            process.ExitCode == 0,
            $"Design-mirror verifier should pass once the queue row is cleared. stdout={stdout} stderr={stderr}");
        AssertEx.True(
            stdout.Contains("stale_paths=0", StringComparison.Ordinal)
            && stdout.Contains("queue_errors=0", StringComparison.Ordinal),
            $"Design-mirror verifier should report a clean mirror. stdout={stdout}");
    }

    private static void DesignMirrorVerificationAllowsSingleBoundedAuditRowForExactStaleBundle()
    {
        string repoRoot = GetRepositoryRoot();
        string readmePath = Path.Combine(repoRoot, ".codex-design", "product", "README.md");
        string queuePath = Path.Combine(repoRoot, ".codex-studio", "published", "QUEUE.generated.yaml");
        string originalReadme = File.ReadAllText(readmePath);
        string originalQueue = File.ReadAllText(queuePath);

        try
        {
            File.WriteAllText(readmePath, originalReadme + "\n<!-- mirror drift regression -->\n");
            string sourceItem = $"{repoRoot.Replace("\\", "/")}/.codex-design/product/README.md";
            File.WriteAllText(
                queuePath,
                $"""
mode: append
items:
  - title: Stabilize design-doc parity hygiene loop
    task: Auto-detect and repair recurring core mirror drift while keeping one bounded queue slice for the affected local design mirror bundle.
    package_id: audit-task-11707
    audit_finding_key: project.design_mirror_missing_or_stale
    audit_scope_id: core
    allowed_paths:
      - .codex-design
    owned_surfaces:
      - design_mirror:core
    source_items:
      - {sourceItem}
source_queue_fingerprint: regression-test
""");

            (int exitCode, string stdout, string stderr) = RunDesignMirrorVerifier(repoRoot);

            AssertEx.True(
                exitCode == 0,
                $"Design-mirror verifier should allow one bounded audit row when it exactly matches the stale mirror bundle. stdout={stdout} stderr={stderr}");
            AssertEx.True(
                stdout.Contains("stale_paths=0", StringComparison.Ordinal) == false
                && stdout.Contains("queue_errors=0", StringComparison.Ordinal),
                $"Design-mirror verifier should accept the stale-plus-single-row bounded state without queue errors. stdout={stdout}");
        }
        finally
        {
            File.WriteAllText(readmePath, originalReadme);
            File.WriteAllText(queuePath, originalQueue);
        }
    }

    private static void DesignMirrorSyncRepairsStaleBundleAndClearsQueueRow()
    {
        string repoRoot = GetRepositoryRoot();
        string readmePath = Path.Combine(repoRoot, ".codex-design", "product", "README.md");
        string queuePath = Path.Combine(repoRoot, ".codex-studio", "published", "QUEUE.generated.yaml");
        string originalReadme = File.ReadAllText(readmePath);
        string originalQueue = File.ReadAllText(queuePath);

        try
        {
            string staleReadme = originalReadme + "\n<!-- mirror drift regression -->\n";
            File.WriteAllText(readmePath, staleReadme);
            string sourceItem = $"{repoRoot.Replace("\\", "/")}/.codex-design/product/README.md";
            File.WriteAllText(
                queuePath,
                $"""
mode: append
items:
  - title: Stabilize design-doc parity hygiene loop
    task: Auto-detect and repair recurring core mirror drift while keeping one bounded queue slice for the affected local design mirror bundle.
    package_id: audit-task-11707
    audit_finding_key: project.design_mirror_missing_or_stale
    audit_scope_id: core
    allowed_paths:
      - .codex-design
    owned_surfaces:
      - design_mirror:core
    source_items:
      - {sourceItem}
source_queue_fingerprint: regression-test
""");

            ProcessStartInfo startInfo = new("python3", "scripts/ai/sync_design_mirror.py")
            {
                WorkingDirectory = repoRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };

            using Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Failed to start design-mirror sync.");
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();

            AssertEx.True(
                process.ExitCode == 0,
                $"Design-mirror sync should repair stale mirror content and clear the bounded queue row. stdout={stdout} stderr={stderr}");
            AssertEx.True(
                stdout.Contains("changed=1", StringComparison.Ordinal)
                && stdout.Contains("queue_cleared=1", StringComparison.Ordinal)
                && stdout.Contains("update .codex-design/product/README.md", StringComparison.Ordinal)
                && stdout.Contains("queue_clear .codex-studio/published/QUEUE.generated.yaml audit-task-11707", StringComparison.Ordinal),
                $"Design-mirror sync should report the repaired mirror file and cleared queue row. stdout={stdout}");
            AssertEx.Equal(
                originalReadme,
                File.ReadAllText(readmePath),
                "Design-mirror sync should restore the canonical README mirror bytes.");
            AssertEx.True(
                !File.ReadAllText(queuePath).Contains("audit-task-11707", StringComparison.Ordinal),
                "Design-mirror sync should remove the bounded audit queue row once the mirror is repaired.");
        }
        finally
        {
            File.WriteAllText(readmePath, originalReadme);
            File.WriteAllText(queuePath, originalQueue);
        }
    }

    private static void DesignMirrorVerificationFailsClosedWhenAuditRowDoesNotMatchStaleBundle()
    {
        string repoRoot = GetRepositoryRoot();
        string readmePath = Path.Combine(repoRoot, ".codex-design", "product", "README.md");
        string queuePath = Path.Combine(repoRoot, ".codex-studio", "published", "QUEUE.generated.yaml");
        string originalReadme = File.ReadAllText(readmePath);
        string originalQueue = File.ReadAllText(queuePath);

        try
        {
            File.WriteAllText(readmePath, originalReadme + "\n<!-- mirror drift regression -->\n");
            string sourceItem = $"{repoRoot.Replace("\\", "/")}/.codex-design/product/VISION.md";
            File.WriteAllText(
                queuePath,
                $"""
mode: append
items:
  - title: Stabilize design-doc parity hygiene loop
    task: Auto-detect and repair recurring core mirror drift while keeping one bounded queue slice for the affected local design mirror bundle.
    package_id: audit-task-11707
    audit_finding_key: project.design_mirror_missing_or_stale
    audit_scope_id: core
    allowed_paths:
      - .codex-design
    owned_surfaces:
      - design_mirror:core
    source_items:
      - {sourceItem}
source_queue_fingerprint: regression-test
""");

            (int exitCode, string stdout, string stderr) = RunDesignMirrorVerifier(repoRoot);

            AssertEx.True(
                exitCode != 0,
                $"Design-mirror verifier should fail closed when the bounded audit row does not match the stale mirror bundle. stdout={stdout} stderr={stderr}");
            AssertEx.True(
                stdout.Contains("audit_task_11707_source_items_mismatch", StringComparison.Ordinal),
                $"Design-mirror verifier should report the stale-bundle mismatch. stdout={stdout}");
        }
        finally
        {
            File.WriteAllText(readmePath, originalReadme);
            File.WriteAllText(queuePath, originalQueue);
        }
    }

    private static void DesignMirrorVerificationFailsClosedWhenDuplicateAuditRowsExist()
    {
        string repoRoot = GetRepositoryRoot();
        string readmePath = Path.Combine(repoRoot, ".codex-design", "product", "README.md");
        string queuePath = Path.Combine(repoRoot, ".codex-studio", "published", "QUEUE.generated.yaml");
        string originalReadme = File.ReadAllText(readmePath);
        string originalQueue = File.ReadAllText(queuePath);

        try
        {
            File.WriteAllText(readmePath, originalReadme + "\n<!-- mirror drift regression -->\n");
            string sourceItem = $"{repoRoot.Replace("\\", "/")}/.codex-design/product/README.md";
            File.WriteAllText(
                queuePath,
                $"""
mode: append
items:
  - title: Stabilize design-doc parity hygiene loop
    task: Auto-detect and repair recurring core mirror drift while keeping one bounded queue slice for the affected local design mirror bundle.
    package_id: audit-task-11707
    audit_finding_key: project.design_mirror_missing_or_stale
    audit_scope_id: core
    allowed_paths:
      - .codex-design
    owned_surfaces:
      - design_mirror:core
    source_items:
      - {sourceItem}
  - title: Duplicate stale mirror row
    task: Duplicate stale mirror row
    package_id: audit-task-11707
    audit_finding_key: project.design_mirror_missing_or_stale
    audit_scope_id: core
    allowed_paths:
      - .codex-design
    owned_surfaces:
      - design_mirror:core
    source_items:
      - {sourceItem}
source_queue_fingerprint: regression-test
""");

            (int exitCode, string stdout, string stderr) = RunDesignMirrorVerifier(repoRoot);

            AssertEx.True(
                exitCode != 0,
                $"Design-mirror verifier should fail closed when duplicate audit rows exist. stdout={stdout} stderr={stderr}");
            AssertEx.True(
                stdout.Contains("duplicate_audit_task_11707_rows=2", StringComparison.Ordinal),
                $"Design-mirror verifier should report duplicate audit rows. stdout={stdout}");
        }
        finally
        {
            File.WriteAllText(readmePath, originalReadme);
            File.WriteAllText(queuePath, originalQueue);
        }
    }

    private static void DesignMirrorVerificationFailsClosedWhenUnexpectedProductMirrorFileRemains()
    {
        string repoRoot = GetRepositoryRoot();
        string extraFilePath = Path.Combine(
            repoRoot,
            ".codex-design",
            "product",
            "unexpected-leftover-mirror-drift-test.md");
        File.WriteAllText(extraFilePath, "# stale leftover\n");

        try
        {
            ProcessStartInfo startInfo = new("python3", "scripts/ai/verify_design_mirror.py")
            {
                WorkingDirectory = repoRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };

            using Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Failed to start design-mirror verifier.");
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();

            AssertEx.True(
                process.ExitCode != 0,
                $"Design-mirror verifier should fail closed when an unexpected leftover product mirror file remains. stdout={stdout} stderr={stderr}");
            AssertEx.True(
                stdout.Contains(".codex-design/product/unexpected-leftover-mirror-drift-test.md", StringComparison.Ordinal),
                $"Design-mirror verifier should report the unexpected leftover product mirror file. stdout={stdout}");
        }
        finally
        {
            if (File.Exists(extraFilePath))
            {
                File.Delete(extraFilePath);
            }
        }
    }

    private static (int ExitCode, string Stdout, string Stderr) RunDesignMirrorVerifier(string repoRoot)
    {
        ProcessStartInfo startInfo = new("python3", "scripts/ai/verify_design_mirror.py")
        {
            WorkingDirectory = repoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start design-mirror verifier.");
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout, stderr);
    }

    private static void ActiveCoreEngineSolutionStaysPurified()
    {
        string repoRoot = GetRepositoryRoot();
        string solutionText = File.ReadAllText(Path.Combine(repoRoot, "Chummer.CoreEngine.sln"));
        string scopeText = File.ReadAllText(Path.Combine(repoRoot, ".codex-design", "repo", "IMPLEMENTATION_SCOPE.md"));
        string projectMilestonesText = File.ReadAllText(Path.Combine(repoRoot, ".codex-design", "repo", "PROJECT_MILESTONES.yaml"));

        string[] excludedSolutionProjects =
        [
            "Chummer.Presentation.Contracts",
            "Chummer.RunServices.Contracts",
            "Chummer.Infrastructure.Browser",
            "ChummerDataViewer",
            "CrashHandler",
            "TextblockConverter",
            "Translator"
        ];

        foreach (string projectName in excludedSolutionProjects)
        {
            AssertEx.True(
                !solutionText.Contains($"\"{projectName}\"", StringComparison.Ordinal),
                $"Active core engine solution must not directly own non-engine project '{projectName}'.");
        }

        string[] quarantinedSurfaces =
        [
            "Chummer.Presentation.Contracts",
            "Chummer.RunServices.Contracts",
            "Chummer.Infrastructure.Browser"
        ];

        foreach (string surface in quarantinedSurfaces)
        {
            AssertEx.True(
                scopeText.Contains(surface, StringComparison.Ordinal)
                || projectMilestonesText.Contains(surface, StringComparison.Ordinal),
                $"Implementation scope or milestone registry should explicitly classify '{surface}' as quarantined non-engine scope.");
            AssertEx.True(
                projectMilestonesText.Contains(surface, StringComparison.Ordinal),
                $"Project milestone registry should explicitly map quarantined surface '{surface}'.");
        }

        string[] retiredHelperRoots =
        [
            "ChummerDataViewer",
            "CrashHandler",
            "TextblockConverter",
            "Translator"
        ];

        foreach (string surface in retiredHelperRoots)
        {
            AssertEx.True(
                !Directory.Exists(Path.Combine(repoRoot, surface)),
                $"Retired helper root '{surface}' must be removed from the core repo.");
            AssertEx.True(
                projectMilestonesText.Contains(surface, StringComparison.Ordinal),
                $"Project milestone registry should explicitly record retired helper surface '{surface}'.");
        }
    }

    private static void LegacyPluginCargoStaysOutsideActiveCoreBoundary()
    {
        string repoRoot = GetRepositoryRoot();
        string coreEngineSolutionText = File.ReadAllText(Path.Combine(repoRoot, "Chummer.CoreEngine.sln"));
        string rootSolutionPath = Path.Combine(repoRoot, "Chummer.sln");
        string rootSolutionText = File.Exists(rootSolutionPath)
            ? File.ReadAllText(rootSolutionPath)
            : string.Empty;
        string helperBacklogText = File.ReadAllText(Path.Combine(repoRoot, "docs", "HELPER_TOOLING_RESIDUAL_BACKLOG.md"));
        string wl111EvidenceText = File.ReadAllText(Path.Combine(repoRoot, "docs", "LEGACY_PLUGIN_PURIFICATION_INCREMENT_WL111.md"));

        AssertEx.True(
            helperBacklogText.Contains("WL-108.1", StringComparison.Ordinal)
            && helperBacklogText.Contains("WL-108.3", StringComparison.Ordinal),
            "Helper tooling backlog must keep WL-108.1 and WL-108.3 explicit.");
        AssertEx.True(
            wl111EvidenceText.Contains("WL-108.1", StringComparison.Ordinal)
            && wl111EvidenceText.Contains("WL-108.3", StringComparison.Ordinal)
            && wl111EvidenceText.Contains("WL-111", StringComparison.Ordinal),
            "WL-111 evidence doc must explicitly map the executed WL-108.1 and WL-108.3 increment.");
        AssertEx.True(
            !coreEngineSolutionText.Contains(@"Plugins\ChummerHub.Client\ChummerHub.Client.csproj", StringComparison.Ordinal)
            && !coreEngineSolutionText.Contains(@"Plugins\SamplePlugin\SamplePlugin.csproj", StringComparison.Ordinal),
            "Active core engine solution must not include legacy plugin projects.");
        AssertEx.True(
            !rootSolutionText.Contains(@"Plugins\ChummerHub.Client\ChummerHub.Client.csproj", StringComparison.Ordinal)
            && !rootSolutionText.Contains(@"Plugins\SamplePlugin\SamplePlugin.csproj", StringComparison.Ordinal),
            "Repo root solution must keep legacy plugin projects outside active solution coverage.");

        string normalizedCoreEngineSolutionText = coreEngineSolutionText.Replace('\\', '/');
        string legacyHubPluginRoot = Path.Combine(repoRoot, "Plugins", "ChummerHub.Client");
        string legacySamplePluginRoot = Path.Combine(repoRoot, "Plugins", "SamplePlugin");
        string legacyPluginLoaderRoot = Path.Combine(repoRoot, "Chummer", "Plugins");
        string[] projectPaths = Directory.EnumerateFiles(repoRoot, "*.csproj", SearchOption.AllDirectories)
            .Where(path => !IsGeneratedOrBuildArtifact(path))
            .ToArray();

        foreach (string projectPath in projectPaths)
        {
            string projectPathRelative = Path.GetRelativePath(repoRoot, projectPath).Replace('\\', '/');
            bool projectIsInActiveCoreSolution = normalizedCoreEngineSolutionText.Contains(projectPathRelative, StringComparison.Ordinal);
            if (!projectIsInActiveCoreSolution)
            {
                continue;
            }

            ProjectItemInclude[] includeItems = ReadProjectItemIncludes(projectPath).ToArray();
            bool couplesToLegacyPluginCargo = includeItems.Any(include =>
                IncludeTargetsPath(include, legacyHubPluginRoot, "/plugins/chummerhub.client/")
                || IncludeTargetsPath(include, legacySamplePluginRoot, "/plugins/sampleplugin/")
                || IncludeTargetsPath(include, legacyPluginLoaderRoot, "/chummer/plugins/"));

            AssertEx.True(
                !couplesToLegacyPluginCargo,
                $"Project '{Path.GetRelativePath(repoRoot, projectPath)}' must not couple active core boundary builds to legacy plugin cargo roots.");
        }
    }

    private static bool IsGeneratedOrBuildArtifact(string path)
    {
        string normalizedPath = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        return normalizedPath.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || normalizedPath.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || normalizedPath.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || normalizedPath.Contains($"{Path.DirectorySeparatorChar}.tmp{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private static string GetLegacyFixtureDirectory()
        => Path.Combine(GetRepositoryRoot(), "Chummer.Tests", "TestFiles");

    private static string GetSr4FixtureDirectory()
        => Path.Combine(GetRepositoryRoot(), "Chummer.CoreEngine.Tests", "Fixtures", "Sr4");

    private static string GetHeroLabFixtureDirectory()
        => Path.Combine(GetRepositoryRoot(), "Chummer.CoreEngine.Tests", "Fixtures", "HeroLab");

    private static string GetRepositoryRoot()
    {
        string directory = AppContext.BaseDirectory;

        while (!string.IsNullOrWhiteSpace(directory))
        {
            if (File.Exists(Path.Combine(directory, "instructions.md")))
            {
                return directory;
            }

            string? parent = Directory.GetParent(directory)?.FullName;
            if (string.Equals(parent, directory, StringComparison.Ordinal))
            {
                break;
            }

            directory = parent ?? string.Empty;
        }

        throw new InvalidOperationException("Unable to locate repository root for fixture loading.");
    }

    private static string GetSiblingRepoRoot(string repoName)
    {
        string repoEnvToken = repoName
            .Replace('-', '_')
            .Replace('.', '_')
            .ToUpperInvariant();
        string explicitRoot = Environment.GetEnvironmentVariable($"CHUMMER_{repoEnvToken}_ROOT") ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(explicitRoot) && Directory.Exists(explicitRoot))
        {
            return explicitRoot;
        }

        string siblingRoot = Path.GetFullPath(Path.Combine(GetRepositoryRoot(), "..", repoName));
        if (Directory.Exists(siblingRoot))
        {
            return siblingRoot;
        }

        throw new InvalidOperationException($"Unable to locate sibling repo root '{repoName}'.");
    }

    private static JsonSerializerOptions GoldenJsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    private sealed record Sr5ParityCorpusFixture(
        string RulesetId,
        string RuntimeProfileId,
        IReadOnlyList<Sr5ParityCorpusCapabilityCase> CapabilityCases);

    private sealed record Sr4ParityCorpusFixture(
        string RulesetId,
        string RuntimeProfileId,
        IReadOnlyList<Sr4ParityCorpusCapabilityCase> CapabilityCases);

    private sealed record Sr4ParityCorpusCapabilityCase(
        string InvocationKind,
        string CapabilityId,
        bool Success,
        IReadOnlyList<string> DiagnosticKeys,
        RulesetCapabilityValue? Output,
        string? ExplainSummaryKey,
        string? ExplainProviderId,
        string? ExplainPackId);

    private sealed record Sr5ParityCorpusCapabilityCase(
        string InvocationKind,
        string CapabilityId,
        bool Success,
        IReadOnlyList<string> DiagnosticKeys,
        RulesetCapabilityValue? Output,
        string? ExplainSummaryKey,
        string? ExplainProviderId,
        string? ExplainPackId);

    private sealed record Sr6ParityCorpusFixture(
        string RulesetId,
        string RuntimeProfileId,
        IReadOnlyList<Sr6ParityCorpusCapabilityCase> CapabilityCases);

    private sealed record Sr6ParityCorpusCapabilityCase(
        string InvocationKind,
        string CapabilityId,
        bool Success,
        IReadOnlyList<string> DiagnosticKeys,
        RulesetCapabilityValue? Output,
        string? ExplainSummaryKey,
        string? ExplainProviderId,
        string? ExplainPackId);

    private readonly record struct ProjectItemInclude(
        string ItemType,
        string AttributeName,
        string RawValue,
        string NormalizedValue,
        string? ResolvedPath);

    private readonly record struct MsBuildDocumentContext(
        XDocument Document,
        string DocumentPath,
        string DocumentDirectory);
}

internal sealed class RecordingBuildLabWorkspaceStore : IWorkspaceStore
{
    private readonly InMemoryWorkspaceStore _inner = new();

    public CharacterWorkspaceId Create(WorkspaceDocument document)
    {
        return _inner.Create(document);
    }

    public CharacterWorkspaceId Create(OwnerScope owner, WorkspaceDocument document)
    {
        return _inner.Create(owner, document);
    }

    public WorkspaceStoreMutationResult CreateWorkspaceDocument(WorkspaceDocument document)
    {
        return _inner.CreateWorkspaceDocument(document);
    }

    public WorkspaceStoreMutationResult CreateWorkspaceDocument(OwnerScope owner, WorkspaceDocument document)
    {
        return _inner.CreateWorkspaceDocument(owner, document);
    }

    public WorkspaceStoreMutationResult CreateWorkspaceDocument(CharacterWorkspaceId id, WorkspaceDocument document)
    {
        return _inner.CreateWorkspaceDocument(id, document);
    }

    public WorkspaceStoreMutationResult CreateWorkspaceDocument(
        OwnerScope owner,
        CharacterWorkspaceId id,
        WorkspaceDocument document)
    {
        return _inner.CreateWorkspaceDocument(owner, id, document);
    }

    public bool TryGet(CharacterWorkspaceId id, out WorkspaceDocument document)
    {
        return _inner.TryGet(id, out document);
    }

    public bool TryGet(OwnerScope owner, CharacterWorkspaceId id, out WorkspaceDocument document)
    {
        return _inner.TryGet(owner, id, out document);
    }

    public WorkspaceStoreReadResult Get(CharacterWorkspaceId id)
    {
        return _inner.Get(id);
    }

    public WorkspaceStoreReadResult Get(OwnerScope owner, CharacterWorkspaceId id)
    {
        return _inner.Get(owner, id);
    }

    public IReadOnlyList<WorkspaceStoreEntry> List()
    {
        return _inner.List();
    }

    public IReadOnlyList<WorkspaceStoreEntry> List(OwnerScope owner)
    {
        return _inner.List(owner);
    }

    public void Save(CharacterWorkspaceId id, WorkspaceDocument document)
    {
        _inner.Save(id, document);
    }

    public void Save(OwnerScope owner, CharacterWorkspaceId id, WorkspaceDocument document)
    {
        _inner.Save(owner, id, document);
    }

    public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(
        CharacterWorkspaceId id,
        long expectedContentRevision,
        WorkspaceDocument document)
    {
        return _inner.ReplaceWorkspaceDocument(id, expectedContentRevision, document);
    }

    public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(
        OwnerScope owner,
        CharacterWorkspaceId id,
        long expectedContentRevision,
        WorkspaceDocument document)
    {
        return _inner.ReplaceWorkspaceDocument(owner, id, expectedContentRevision, document);
    }

    public WorkspaceStoreMutationResult SaveCheckpoint(CharacterWorkspaceId id, long expectedContentRevision)
    {
        return _inner.SaveCheckpoint(id, expectedContentRevision);
    }

    public WorkspaceStoreMutationResult SaveCheckpoint(
        OwnerScope owner,
        CharacterWorkspaceId id,
        long expectedContentRevision)
    {
        return _inner.SaveCheckpoint(owner, id, expectedContentRevision);
    }

    public WorkspaceStoreMutationResult Delete(CharacterWorkspaceId id, long expectedContentRevision)
    {
        return _inner.Delete(id, expectedContentRevision);
    }

    public WorkspaceStoreMutationResult Delete(
        OwnerScope owner,
        CharacterWorkspaceId id,
        long expectedContentRevision)
    {
        return _inner.Delete(owner, id, expectedContentRevision);
    }

    public bool Delete(CharacterWorkspaceId id)
    {
        return _inner.Delete(id);
    }

    public bool Delete(OwnerScope owner, CharacterWorkspaceId id)
    {
        return _inner.Delete(owner, id);
    }
}

internal sealed class RecordingBuildLabWorkspaceCodec : IRulesetWorkspaceCodec
{
    public string RulesetId => RulesetDefaults.Sr5;

    public int SchemaVersion => 1;

    public string PayloadKind => "test/build-lab";

    public WorkspacePayloadEnvelope WrapImport(string rulesetId, WorkspaceImportDocument document)
    {
        throw new NotSupportedException();
    }

    public CharacterFileSummary ParseSummary(WorkspacePayloadEnvelope envelope)
    {
        return new CharacterFileSummary("Codec Runner", "Runner", "Human", "Priority", "1.0", "1.0", 0m, 0m, true);
    }

    public object ParseSection(string sectionId, WorkspacePayloadEnvelope envelope)
    {
        if (!string.Equals(sectionId, "build-lab", StringComparison.Ordinal))
        {
            throw new NotSupportedException();
        }

        return new BuildLabConceptIntakeProjection(
            WorkspaceId: "pending-workspace",
            WorkflowId: "workflow.build-lab",
            Title: "Codec Runner Build Lab Intake",
            Summary: "Codec-provided Build Lab payload.",
            RulesetId: RulesetDefaults.Sr5,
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
            Actions: []);
    }

    public CharacterValidationResult Validate(WorkspacePayloadEnvelope envelope)
    {
        throw new NotSupportedException();
    }

    public WorkspacePayloadEnvelope UpdateMetadata(WorkspacePayloadEnvelope envelope, UpdateWorkspaceMetadata command)
    {
        throw new NotSupportedException();
    }

    public WorkspaceDownloadReceipt BuildDownload(CharacterWorkspaceId id, WorkspacePayloadEnvelope envelope, WorkspaceDocumentFormat format)
    {
        throw new NotSupportedException();
    }

    public DataExportBundle BuildExportBundle(WorkspacePayloadEnvelope envelope)
    {
        throw new NotSupportedException();
    }
}

internal static class AssertEx
{
    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{message} Expected: {expected}. Actual: {actual}.");
        }
    }

    public static void NotNull<T>(T? value, string message) where T : class
    {
        if (value is null)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static void SequenceEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual, string message)
    {
        T[] expectedItems = expected.ToArray();
        T[] actualItems = actual.ToArray();
        if (!expectedItems.SequenceEqual(actualItems))
        {
            throw new InvalidOperationException(
                $"{message} Expected: [{string.Join(", ", expectedItems)}]. Actual: [{string.Join(", ", actualItems)}].");
        }
    }
}

internal static class CodecFactory
{
    public static Sr6WorkspaceCodec CreateSr6WorkspaceCodec(
        ICharacterFileQueries? fileQueries = null,
        ICharacterSectionQueries? sectionQueries = null,
        ICharacterMetadataCommands? metadataCommands = null)
    {
        fileQueries ??= new XmlCharacterFileQueries(new CharacterFileService());
        sectionQueries ??= new XmlCharacterSectionQueries(new CharacterSectionService());
        metadataCommands ??= new XmlCharacterMetadataCommands(new CharacterFileService());
        return new Sr6WorkspaceCodec(fileQueries, sectionQueries, metadataCommands);
    }
}
