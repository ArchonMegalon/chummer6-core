from __future__ import annotations

import copy
import hashlib
import importlib.util
import io
import json
import os
import re
import subprocess
import sys
import tarfile
import tempfile
import textwrap
import unittest
from unittest import mock
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path


REPO_ROOT = Path(__file__).resolve().parents[1]
SCRIPT_PATH = REPO_ROOT / "scripts/ai/runtime-package-plane.py"
MODULE_SPEC = importlib.util.spec_from_file_location("runtime_package_plane", SCRIPT_PATH)
if MODULE_SPEC is None or MODULE_SPEC.loader is None:
    raise RuntimeError("runtime package plane validator is unavailable")
runtime = importlib.util.module_from_spec(MODULE_SPEC)
sys.modules[MODULE_SPEC.name] = runtime
MODULE_SPEC.loader.exec_module(runtime)


class RuntimePackageLockTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.lock_path = REPO_ROOT / "eng/runtime-package-plane.lock.json"
        cls.lock = runtime.load_lock(cls.lock_path)

    def test_checked_repository_matches_immutable_runtime_lock(self) -> None:
        runtime.validate_repository(REPO_ROOT, self.lock)

    def test_runtime_source_commit_is_fail_closed(self) -> None:
        altered = copy.deepcopy(self.lock)
        altered["runtime_source"]["commit"] = "0" * 40
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "runtime source authority"):
            runtime.validate_lock_payload(altered)

    def test_candidate_version_is_fail_closed(self) -> None:
        altered = copy.deepcopy(self.lock)
        altered["package_version"] += ".newer"
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "version is not exact"):
            runtime.validate_lock_payload(altered)

    def test_candidate_version_is_bound_to_runtime_source_prefix(self) -> None:
        self.assertRegex(
            runtime.PACKAGE_VERSION,
            rf"^0\.0\.0-packageplane\.candidate\.v[0-9]{{8}}\.[1-9][0-9]*\.sh{runtime.SOURCE_COMMIT[:13]}$",
        )

    def test_candidate_version_advances_past_hash_only_dependency_floors(self) -> None:
        # NuGet compares these nonnumeric prerelease labels lexically. The
        # dated v epoch sorts after every old sh<hash>, regardless of SHA order.
        label = runtime.PACKAGE_VERSION.split("candidate.", 1)[1].split(".", 1)[0]
        self.assertGreater(label, "shfffffffffffff")
        self.assertIn(f'candidate_version="{runtime.PACKAGE_VERSION}"',
                      (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text())

    def test_candidate_is_bound_to_exact_sr5_recovery_backport(self) -> None:
        self.assertEqual("01fec7f0e4c427ea2d0b70f032ab6c05b2f5ba3c", runtime.SOURCE_COMMIT)
        self.assertEqual("0.0.0-packageplane.candidate.v20261208.195323.sh01fec7f0e4c42", runtime.PACKAGE_VERSION)

    def test_recovery_transaction_rows_are_in_the_required_consumer(self) -> None:
        verifier = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text()
        selected = verifier.split("natural_recovery_filter='", 1)[1].split("'", 1)[0]
        self.assertEqual("FullyQualifiedName~CharacterSr5NaturalRecoveryTransactionTests", selected)
        isolated_test = verifier.split('dotnet test "$consumer_root/Chummer.Tests/Chummer.Tests.csproj"', 1)[1]
        self.assertIn("$portable_workspace_filter|$natural_recovery_filter|", isolated_test)

    def test_recovery_candidate_advances_past_previous_shared_release(self) -> None:
        dated = runtime.PACKAGE_VERSION.split("candidate.v", 1)[1].split(".")
        self.assertGreater((int(dated[0]), int(dated[1])), (20261208, 91946))

    def test_workspace_native_payload_roundtrips_are_in_the_required_consumer(self) -> None:
        verifier = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text()
        actual_filter = verifier.split("portable_workspace_filter='", 1)[1].split("'", 1)[0]
        self.assertEqual('FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Export_import_|FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Portable_envelope_dispatch_preserves_sr6_hero_lab_json_import|FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Export_builds_receipt_from_ruleset_codec_sections|FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Export_marks_bounded_loss_when_portable_sections_are_missing|FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Import_json_marks_portable_dossier_review_posture|FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Import_get_profile_update_and_save_roundtrip|FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Import_accepts_xml_with_utf8_bom_prefix|FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Import_with_owner_scope_routes_create_through_owner_scoped_store|FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Import_does_not_create_workspace_when_summary_parse_fails', actual_filter)
        isolated_test = verifier.split('dotnet test "$consumer_root/Chummer.Tests/Chummer.Tests.csproj"', 1)[1]
        self.assertIn("$sr6_spell_runtime_filter|$portable_workspace_filter|", isolated_test)

    def test_previous_recipe_cannot_stand_in_for_sr6_spell_runtime(self) -> None:
        for field, value in (
            ("runtime_source", {"repository": runtime.SOURCE_REPOSITORY, "commit": "8c9a0792dad4e1d1e4435cce6811475666a5f98c"}),
            ("runtime_source", {"repository": runtime.SOURCE_REPOSITORY, "commit": "2d9677304947505e56ff6865ee4e8eb69e637aa2"}),
            ("package_version", "0.0.0-packageplane.candidate.v20261122.9867.sh8c9a0792dad4e"),
            ("runtime_source", {"repository": runtime.SOURCE_REPOSITORY,
                                "commit": "903be22902d51769a8742cb2778dbf4bf3385ac8"}),
            ("package_version", "0.0.0-packageplane.candidate.v20261114.1.sh903be22902d51"),
        ):
            altered = copy.deepcopy(self.lock)
            altered[field] = value
            with self.subTest(field=field), self.assertRaises(runtime.RuntimePackagePlaneError):
                runtime.validate_lock_payload(altered)

    def test_sr6_spell_runtime_controls_are_in_the_required_consumer(self) -> None:
        verifier = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text()
        selected = verifier.split("sr6_spell_runtime_filter='", 1)[1].split("'", 1)[0]
        self.assertEqual(
            "FullyQualifiedName~Sr6CreationFoundationTests.Spell_runtime_|"
            "FullyQualifiedName~Sr6CreationFoundationTests.Character_projection_keeps_spell_and_form_source_identity_without_invented_runtime_stats|"
            "FullyQualifiedName~Sr6CreationFoundationTests.Sr6_finalization_does_not_promote_unresolved_equipment_or_magical_tradition|"
            "FullyQualifiedName~Sr6CreationFoundationTests.Tradition_selection_resolves_magical_tradition_and_materializes|"
            "FullyQualifiedName~Sr6CreationFoundationTests.Spells_and_rituals_share_one_creation_pool_save_and_cold_reopen|"
            "FullyQualifiedName~Sr6CreationFoundationTests.Spell_freeze_is_detached_canonical_and_redigested_forgery_is_not_authority",
            selected,
        )
        isolated_test = verifier.split('dotnet test "$consumer_root/Chummer.Tests/Chummer.Tests.csproj"', 1)[1]
        self.assertIn("$career_magic_filter|$sr6_spell_runtime_filter|", isolated_test)
        for member in (
            "Chummer.Rulesets.Sr6/Sr6CreationSpellProfiles.cs",
            "Chummer.Rulesets.Sr6/Sr6CreationCharacterProjector.cs",
            "Chummer.Tests/Sr6CreationSpellTests.cs",
            "Chummer.Tests/Sr6CreationCharacterProjectionTests.cs",
            "Chummer.Tests/Sr6CreationFinalizationTests.cs",
        ):
            with self.subTest(member=member):
                runtime._run(("git", "cat-file", "-e", f"{runtime.SOURCE_COMMIT}:{member}"), cwd=REPO_ROOT)

    def test_career_magic_intake_is_in_runtime_and_required_consumer_tests(self) -> None:
        script = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text()
        self.assertIn("career_magic_filter='FullyQualifiedName~CharacterAdeptPowerPointRulesTests|"
                      "FullyQualifiedName~WorkspaceCharacterCareerPowerTests|"
                      "FullyQualifiedName~CharacterCareerInitiationTests'", script)
        self.assertIn("$private_runtime_filter|$career_magic_filter|", script)
        for member in (
            "Chummer.Contracts/Characters/CharacterCareerMagicRead.cs",
            "Chummer.Contracts/Characters/CharacterCareerPower.cs",
            "Chummer.Contracts/Characters/CharacterCareerInitiation.cs",
            "Chummer.Application/Characters/OwnerBoundCharacterCareerMagicReader.cs",
            "Chummer.Infrastructure/Workspaces/FileWorkspaceStore.CareerPowers.cs",
            "Chummer.Infrastructure/Workspaces/FileWorkspaceStore.CareerInitiation.cs",
        ):
            with self.subTest(member=member):
                runtime._run(("git", "cat-file", "-e", f"{runtime.SOURCE_COMMIT}:{member}"), cwd=REPO_ROOT)

    def test_career_catalog_source_regressions_are_in_the_required_consumer(self) -> None:
        script = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text()
        self.assertIn("source_input_filter='FullyQualifiedName~FileSystemCharacterSourceDataResolverTests|"
                      "FullyQualifiedName~CareerCatalog1158'", script)
        self.assertIn("$source_input_filter|", script)
        for member in (
            "Chummer.Tests/CharacterCreationRuleSourceCaptureTests.CareerCatalog1158.cs",
            "Chummer.Tests/WorkspaceCharacterCareerPowerTests.Catalog1158.cs",
        ):
            with self.subTest(member=member):
                runtime._run(("git", "cat-file", "-e", f"{runtime.SOURCE_COMMIT}:{member}"), cwd=REPO_ROOT)

    def test_pre_life_module_authority_cannot_stand_in_for_current_runtime(self) -> None:
        for field, value in (
            ("runtime_source", {"repository": runtime.SOURCE_REPOSITORY,
                                "commit": "d1c6e3d22360ce61fd32ed58cb571ac2b50b070d"}),
            ("package_version", "0.0.0-packageplane.candidate.shd1c6e3d22360c"),
        ):
            altered = copy.deepcopy(self.lock)
            altered[field] = value
            with self.subTest(field=field), self.assertRaises(runtime.RuntimePackagePlaneError):
                runtime.validate_lock_payload(altered)

    def test_life_module_completion_book_and_sr6_apis_are_in_package_consumer(self) -> None:
        script = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(encoding="utf-8")
        for name in (
            "WorkspaceLocalAdoptionService", "WorkspaceLocalAdoptionReview",
            "WorkspaceLocalAdoptionResult", "AdoptLocalCheckpoint",
            "CharacterCreationTalentRestrictionSelection",
            "CharacterCreationTalentRestrictionCatalog",
            "CharacterCreationTalentSpiritCategory",
            "IOwnerBoundCharacterCreationLifeModuleFinalizationService",
            "IOwnerBoundCharacterCreationLifeModuleJourneyService",
            "OwnerBoundCharacterCreationLifeModuleJourneyService",
            "CharacterCreationFoundationFinalizationConfirmRequest",
            "IOwnerBoundLifeModuleBookService", "OriginStoryArcSeed",
            "IOwnerBoundLifeModuleAvailabilityService", "LifeModuleDecisionAvailabilitySnapshot",
            "LifeModuleDecisionAvailabilityRequest",
            "ISr6CreationFoundationService", "Sr6CreationFinalizationReview",
        ):
            with self.subTest(name=name):
                self.assertIn(name, script)
        for member in (
            "Chummer.Application/Characters/OwnerBoundCharacterCreationLifeModuleFinalizationService.cs",
            "Chummer.Application/Characters/IOwnerBoundCharacterCreationLifeModuleJourneyService.cs",
            "Chummer.Application/Characters/OwnerBoundCharacterCreationLifeModuleJourneyService.cs",
            "Chummer.Application/LifeModules/OwnerBoundLifeModuleBookService.cs",
            "Chummer.Infrastructure/Workspaces/FileWorkspaceStore.LifeModuleFinalization.cs",
            "Chummer.Tests/CharacterCreationFoundationDraftApplyAuthorityTests.OperationScope.cs",
            "Chummer.Tests/CharacterCreationFoundationDraftApplyAuthorityTests.QualityComments.cs",
            "Chummer.Rulesets.Sr6/Sr6CreationFoundationService.cs",
        ):
            with self.subTest(member=member):
                runtime._run(("git", "cat-file", "-e", f"{runtime.SOURCE_COMMIT}:{member}"), cwd=REPO_ROOT)

    def test_pending_reopen_only_authority_cannot_stand_in_for_karma_completion(self) -> None:
        for field, value in (
            ("runtime_source", {"repository": runtime.SOURCE_REPOSITORY,
                                "commit": "e66adccf06fb8bee96264b9a9112f970508e6e97"}),
            ("package_version", "0.0.0-packageplane.candidate.she66adccf06fb8"),
        ):
            altered = copy.deepcopy(self.lock)
            altered[field] = value
            with self.subTest(field=field), self.assertRaises(runtime.RuntimePackagePlaneError):
                runtime.validate_lock_payload(altered)

    def test_pre_draft_contacts_authority_cannot_stand_in_for_pending_finalization(self) -> None:
        for field, value in (
            ("runtime_source", {"repository": runtime.SOURCE_REPOSITORY,
                                "commit": "071c93e6f37a35d280265c990be39eb0a2f17e53"}),
            ("package_version", "0.0.0-packageplane.candidate.sh071c93e6f37a3"),
        ):
            altered = copy.deepcopy(self.lock)
            altered[field] = value
            with self.subTest(field=field), self.assertRaises(runtime.RuntimePackagePlaneError):
                runtime.validate_lock_payload(altered)

    def test_karma_completion_and_owner_commit_are_in_the_frozen_source(self) -> None:
        for member in (
            "Chummer.Contracts/Characters/CharacterCreationKarmaFinalizationModels.cs",
            "Chummer.Contracts/Characters/CharacterCreationKarmaFinalizationBudgetModels.cs",
            "Chummer.Contracts/Characters/CharacterCreationKarmaLifestylesModels.cs",
            "Chummer.Application/Characters/CharacterCreationKarmaLifestylesRules.cs",
            "Chummer.Contracts/Characters/CharacterCreationKarmaMagicModels.cs",
            "Chummer.Application/Characters/CharacterCreationKarmaMagicRules.cs",
            "Chummer.Application/Characters/CharacterCreationKarmaMagicSelectionRules.cs",
            "Chummer.Contracts/Characters/CharacterCreationContactsModels.cs",
            "Chummer.Application/Characters/CharacterCreationContactsService.cs",
            "Chummer.Application/Characters/CharacterCreationContactReceiptLedgerIntegrity.cs",
            "Chummer.Application/Characters/CharacterCreationContactsDraftRules.cs",
            "Chummer.Application/Characters/IOwnerBoundCharacterCreationLifestylesReader.cs",
            "Chummer.Application/Characters/OwnerBoundCharacterCreationLifestylesReader.cs",
            "Chummer.Application/Characters/CharacterCreationKarmaEffectsProjector.cs",
            "Chummer.Application/Characters/CharacterCreationLifestyleImprovementRules.cs",
            "Chummer.Application/Characters/ICharacterCreationKarmaMetatypeService.cs",
            "Chummer.Application/Characters/IOwnerBoundCharacterCreationKarmaMetatypeService.cs",
            "Chummer.Application/Characters/CharacterCreationKarmaMetatypeService.Finalization.cs",
            "Chummer.Application/Characters/CharacterCreationKarmaFinalizationTransaction.cs",
            "Chummer.Infrastructure/Workspaces/FileWorkspaceStore.KarmaFinalization.cs",
            "Chummer.Tests/CharacterCreationBootstrapServiceTests.cs",
        ):
            with self.subTest(member=member):
                runtime._run(("git", "cat-file", "-e", f"{runtime.SOURCE_COMMIT}:{member}"), cwd=REPO_ROOT)

    def test_previous_workspace_question_source_authority_cannot_stand_in(self) -> None:
        altered = copy.deepcopy(self.lock)
        altered["runtime_source"]["commit"] = "3bc5fe725fd2bbbad0333c5c7a3f849e53808c4f"
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "runtime source authority"):
            runtime.validate_lock_payload(altered)
        altered = copy.deepcopy(self.lock)
        altered["package_version"] = "0.0.0-packageplane.candidate.sh3bc5fe725fd2b"
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "runtime package version"):
            runtime.validate_lock_payload(altered)

    def test_previous_private_runtime_authority_cannot_stand_in_for_pending_build_methods(self) -> None:
        for stale in ("source", "version"):
            altered = copy.deepcopy(self.lock)
            if stale == "source":
                altered["runtime_source"]["commit"] = "54398fa0dfe60b4f00aac40d333882b7f7cc2886"
            else:
                altered["package_version"] = "0.0.0-packageplane.candidate.sh54398fa0dfe60"
            with self.subTest(stale=stale), self.assertRaises(runtime.RuntimePackagePlaneError):
                runtime.validate_lock_payload(altered)

    def test_previous_grounded_query_authority_cannot_stand_in_for_private_runtime(self) -> None:
        for stale in ("source", "version"):
            altered = copy.deepcopy(self.lock)
            if stale == "source":
                altered["runtime_source"]["commit"] = "3fcfe22a6f5c210fd49fa95b724a84a78579da0e"
            else:
                altered["package_version"] = "0.0.0-packageplane.candidate.sh3fcfe22a6f5c2"
            with self.subTest(stale=stale), self.assertRaises(runtime.RuntimePackagePlaneError):
                runtime.validate_lock_payload(altered)

    def test_previous_runtime_authority_cannot_stand_in_for_owner_finalization(self) -> None:
        for stale in ("source", "version"):
            altered = copy.deepcopy(self.lock)
            if stale == "source":
                altered["runtime_source"]["commit"] = "f7500ef8c2f597bac67bc3f53620d50b7a17d00a"
            else:
                altered["package_version"] = "0.0.0-packageplane.candidate.shf7500ef8c2f59"
            with self.subTest(stale=stale), self.assertRaises(runtime.RuntimePackagePlaneError):
                runtime.validate_lock_payload(altered)

    def test_previous_finalization_authority_cannot_stand_in_for_owner_prerequisite(self) -> None:
        for stale in ("source", "version"):
            altered = copy.deepcopy(self.lock)
            if stale == "source":
                altered["runtime_source"]["commit"] = "b32ee7d37b539cf21a51e9220ff76bffe37a67a4"
            else:
                altered["package_version"] = "0.0.0-packageplane.candidate.shb32ee7d37b539"
            with self.subTest(stale=stale), self.assertRaises(runtime.RuntimePackagePlaneError):
                runtime.validate_lock_payload(altered)

    def test_previous_prerequisite_authority_cannot_stand_in_for_source_operation_reuse(self) -> None:
        for stale in ("source", "version"):
            altered = copy.deepcopy(self.lock)
            if stale == "source":
                altered["runtime_source"]["commit"] = "aeeb4717633e3528fbec9cadd8233c4ac094503b"
            else:
                altered["package_version"] = "0.0.0-packageplane.candidate.shaeeb4717633e3"
            with self.subTest(stale=stale), self.assertRaises(runtime.RuntimePackagePlaneError):
                runtime.validate_lock_payload(altered)

    def test_previous_source_reuse_authority_cannot_stand_in_for_canonical_digest(self) -> None:
        for stale in ("source", "version"):
            altered = copy.deepcopy(self.lock)
            if stale == "source":
                altered["runtime_source"]["commit"] = "181faa98a540294b72e6fe177751fd4308590fae"
                expected_error = "runtime source authority is not exact"
            else:
                altered["package_version"] = "0.0.0-packageplane.candidate.sh181faa98a5402"
                expected_error = "runtime package version is not exact"
            with self.subTest(stale=stale), self.assertRaisesRegex(runtime.RuntimePackagePlaneError, expected_error):
                runtime.validate_lock_payload(altered)

    def test_owner_admission_and_strict_inventory_are_bound_to_semantic_source(self) -> None:
        self.assertEqual(48, len(runtime.OWNER_ADMISSION_AUTHORITY_PATHS))
        self.assertEqual(48, len(set(runtime.OWNER_ADMISSION_AUTHORITY_PATHS)))
        for member in runtime.OWNER_ADMISSION_AUTHORITY_PATHS:
            with self.subTest(member=member):
                runtime._run(("git", "cat-file", "-e", f"{runtime.SOURCE_COMMIT}:{member}"), cwd=REPO_ROOT)

    def test_complete_continuation_members_are_bound_to_semantic_source(self) -> None:
        self.assertEqual(40, len(runtime.WORKSPACE_CONTINUATION_AUTHORITY_PATHS))
        self.assertEqual(40, len(set(runtime.WORKSPACE_CONTINUATION_AUTHORITY_PATHS)))
        for member in runtime.WORKSPACE_CONTINUATION_AUTHORITY_PATHS:
            with self.subTest(member=member):
                runtime._run(("git", "cat-file", "-e", f"{runtime.SOURCE_COMMIT}:{member}"), cwd=REPO_ROOT)

    def test_prerequisite_and_finalization_owner_members_are_explicit(self) -> None:
        expected = {
            "Chummer.Application/Characters/IOwnerBoundCharacterCreationPrerequisiteService.cs",
            "Chummer.Application/Characters/OwnerBoundCharacterCreationPrerequisiteService.cs",
            "Chummer.Application/Characters/OwnerBoundCreationWorkspaceStore.cs",
            "Chummer.Application/Characters/IOwnerBoundCharacterCreationLifestylesService.cs",
            "Chummer.Application/Characters/OwnerBoundCharacterCreationLifestylesService.cs",
            "Chummer.Application/Characters/IOwnerBoundCharacterCreationFinalizationService.cs",
            "Chummer.Application/Characters/OwnerBoundCharacterCreationFinalizationService.cs",
            "Chummer.Tests/OwnerBoundCharacterCreationPrerequisiteServiceTests.cs",
            "Chummer.Tests/OwnerBoundCharacterCreationFinalizationServiceTests.cs",
            "Chummer.Tests/CharacterCreationPrerequisiteServiceTests.cs",
        }
        self.assertTrue(expected.issubset(runtime.OWNER_ADMISSION_AUTHORITY_PATHS))

    def test_package_only_consumer_compiles_both_original_owner_wizard_apis(self) -> None:
        script = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(encoding="utf-8")
        probe = script.split('cat >"$runtime_consumer_root/BoundaryProbe.cs" <<\'EOF\'\n', 1)[1].split('\nEOF', 1)[0]
        for domain in ("Prerequisite", "Finalization"):
            interface = f"IOwnerBoundCharacterCreation{domain}Service"
            implementation = f"OwnerBoundCharacterCreation{domain}Service"
            pattern = (rf"public static {interface} Owner{domain}\(\s*"
                       rf"{implementation} service\) => service;")
            self.assertRegex(probe, pattern)
        self.assertIn("IOwnerBoundCharacterCreationLifestylesReader OwnerLifestyles(", probe)
        self.assertIn("OwnerBoundCharacterCreationLifestylesReader reader) => reader;", probe)
        self.assertIn("CharacterCreationLifestyleResult<CharacterCreationLifestylesState> LoadLifestylesForOriginalOwner(", probe)
        self.assertIn("IOwnerBoundCharacterCreationLifestylesReader reader, OwnerContextStamp originalOwner,", probe)
        self.assertIn("CharacterCreationLifestylesLoadRequest request) => reader.Load(originalOwner, request);", probe)
        calls = (
            ("Prerequisite", "Load", "LoadPrerequisiteForOriginalOwner",
             "CharacterCreationFoundationResult<CharacterCreationPrerequisiteState>",
             "CharacterCreationPrerequisiteLoadRequest"),
            ("Prerequisite", "Preview", "PreviewPrerequisiteForOriginalOwner",
             "CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview>",
             "CharacterCreationPrerequisitePreviewRequest"),
            ("Prerequisite", "Confirm", "ConfirmPrerequisiteForOriginalOwner",
             "CharacterCreationFoundationResult<CharacterCreationPrerequisiteReceipt>",
             "CharacterCreationPrerequisiteConfirmRequest"),
            ("Finalization", "Load", "LoadFinalizationForOriginalOwner",
             "CharacterCreationFinalizationResult<CharacterCreationFinalizationState>",
             "CharacterCreationFinalizationLoadRequest"),
            ("Finalization", "Review", "ReviewFinalizationForOriginalOwner",
             "CharacterCreationFinalizationResult<CharacterCreationFinalizationReview>",
             "CharacterCreationFinalizationReviewRequest"),
            ("Finalization", "Confirm", "ConfirmFinalizationForOriginalOwner",
             "CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt>",
             "CharacterCreationFinalizationConfirmRequest"),
            ("Finalization", "LookupReceipt", "LookupFinalizationForOriginalOwner",
             "CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt>",
             "CharacterCreationFinalizationReceiptLookupRequest"),
        )
        for domain, verb, method, result, request in calls:
            interface = f"IOwnerBoundCharacterCreation{domain}Service"
            pattern = (rf"public static {re.escape(result)} {method}\(\s*"
                       rf"{interface} service, OwnerContextStamp owner,\s*"
                       rf"{request} request\) => service\.{verb}\(owner, request\);")
            with self.subTest(method=method):
                self.assertRegex(probe, pattern)

    def test_package_only_consumer_compiles_optional_source_operation_scope(self) -> None:
        script = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(encoding="utf-8")
        probe = script.split('cat >"$runtime_consumer_root/BoundaryProbe.cs" <<\'EOF\'\n', 1)[1].split('\nEOF', 1)[0]
        self.assertIn("using Chummer.Infrastructure.Xml;", probe)
        self.assertRegex(
            probe,
            r"public static ICharacterSourceDataResolverOperationScopeFactory SourceOperationFactory\(\s*"
            r"FileSystemCharacterSourceDataResolver resolver\) => resolver;",
        )
        self.assertRegex(
            probe,
            r"public static bool ResolvePrerequisiteSourceInOperation\(\s*"
            r"ICharacterSourceDataResolverOperationScopeFactory factory, string characterXml\)\s*\{\s*"
            r"using ICharacterSourceDataResolverOperationScope scope = factory\.CreateOperationScope\(\);\s*"
            r"ICharacterSourceDataContext\? context = scope\.TryCreateContext\(characterXml\);\s*"
            r"return context is not null\s*"
            r"&& context\.TryResolveCreationPrerequisiteAuthority\(out CharacterCreationPrerequisiteAuthority authority\)\s*"
            r"&& authority\.IsAuthoritative;\s*\}",
        )

    def test_package_only_consumer_compiles_workspace_rule_question_boundary(self) -> None:
        script = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(encoding="utf-8")
        probe = script.split('cat >"$runtime_consumer_root/BoundaryProbe.cs" <<\'EOF\'\n', 1)[1].split('\nEOF', 1)[0]
        self.assertRegex(
            probe,
            r"public static WorkspaceRuleQuestionResult ResolveWorkspaceRuleQuestion\(\s*"
            r"IWorkspaceRuleQuestionService service,\s*OwnerContextStamp owner,\s*"
            r"WorkspaceRuleQuestionRequest request\)\s*=> service\.Resolve\(owner, request\);",
        )
        self.assertRegex(
            probe,
            r"public static BuildGhostProviderValidationResult ValidateWorkspaceRuleProviderAnswer\(\s*"
            r"IWorkspaceRuleProviderAnswerService service,\s*OwnerContextStamp owner,\s*"
            r"WorkspaceRuleQuestionRequest request,\s*string requestId,\s*"
            r"BuildGhostProviderAnswer\? answer\)\s*=> service\.Validate\(owner, request, requestId, answer\);",
        )
        for member in (
            "using Chummer.Application.Explain;",
            "using Chummer.Contracts.BuildGhost;",
            "using Chummer.Infrastructure.Explain;",
            "WorkspaceRuleQuestionService",
            "WorkspaceRuleProviderAnswerService",
            "IWorkspaceRuleQuestionService service",
            "IWorkspaceRuleProviderAnswerService service",
            "OwnerContextStamp owner",
            "WorkspaceRuleQuestionRequest request",
            "service.Resolve(owner, request)",
            "service.Validate(owner, request, requestId, answer)",
            "WorkspaceRuleQuestionSchemas.ProviderAnswerV1",
        ):
            with self.subTest(member=member):
                self.assertIn(member, probe)

    def test_workspace_rule_question_members_are_bound_to_runtime_source(self) -> None:
        expected = {
            "Chummer.Application/Characters/ICharacterSourceDataResolver.cs",
            "Chummer.Infrastructure/Xml/FileSystemCharacterSourceDataResolver.cs",
            "Chummer.Tests/FileSystemCharacterSourceDataResolverTests.cs",
            "Chummer.Contracts/BuildGhost/WorkspaceRuleQuestionContracts.cs",
            "Chummer.Application/Explain/IWorkspaceRuleQuestionService.cs",
            "Chummer.Application/Explain/IWorkspaceRuleProviderAnswerService.cs",
            "Chummer.Infrastructure/Explain/WorkspaceRuleQuestionService.cs",
            "Chummer.Infrastructure/Explain/WorkspaceRuleProviderAnswerService.cs",
            "Chummer.Infrastructure/DependencyInjection/ServiceCollectionExtensions.cs",
            "Chummer.Tests/WorkspaceRuleQuestionIntegrityTests.cs",
            "Chummer.Tests/WorkspaceRuleQuestionServiceTests.cs",
            "Chummer.Tests/Chummer.CreationResources.Tests.csproj",
        }
        self.assertEqual(expected, set(runtime.WORKSPACE_RULE_QUESTION_AUTHORITY_PATHS))
        self.assertEqual(len(expected), len(runtime.WORKSPACE_RULE_QUESTION_AUTHORITY_PATHS))
        for member in runtime.WORKSPACE_RULE_QUESTION_AUTHORITY_PATHS:
            with self.subTest(member=member):
                runtime._run(("git", "cat-file", "-e", f"{runtime.SOURCE_COMMIT}:{member}"), cwd=REPO_ROOT)

    def test_isolated_lane_executes_source_input_regressions(self) -> None:
        script = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(encoding="utf-8")
        self.assertIn("\nsource_input_filter='FullyQualifiedName~FileSystemCharacterSourceDataResolverTests|FullyQualifiedName~CareerCatalog1158'\n", script)
        invocation = script.split('dotnet test "$consumer_root/Chummer.Tests/Chummer.Tests.csproj"', 1)[1].split('\n\n', 1)[0]
        self.assertIn('--filter "$local_owner_filter|$finalization_filter|$prerequisite_filter|$source_input_filter|', invocation)

    def test_private_runtime_members_are_bound_to_runtime_source(self) -> None:
        expected = {
            "Chummer.Infrastructure/Owners/RequestOwnerContextAccessor.cs",
            "Chummer.Infrastructure/Workspaces/OwnedWorkspaceScratchDirectory.cs",
            "Chummer.Infrastructure/Workspaces/PrivateWorkspaceRuleRuntime.cs",
            "Chummer.Infrastructure/Workspaces/PrivateWorkspaceRuleRuntimeFactory.cs",
            "Chummer.Tests/PrivateWorkspaceRuleRuntimeTests.cs",
            "Chummer.Tests/RequestOwnerContextLifetimeTests.cs",
        }
        self.assertEqual(expected, set(runtime.PRIVATE_WORKSPACE_RUNTIME_AUTHORITY_PATHS))
        self.assertEqual(6, len(runtime.PRIVATE_WORKSPACE_RUNTIME_AUTHORITY_PATHS))
        for member in runtime.PRIVATE_WORKSPACE_RUNTIME_AUTHORITY_PATHS:
            with self.subTest(member=member):
                runtime._run(("git", "cat-file", "-e", f"{runtime.SOURCE_COMMIT}:{member}"), cwd=REPO_ROOT)

    def test_package_only_consumer_compiles_actual_private_runtime_lifetime(self) -> None:
        script = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(encoding="utf-8")
        probe = script.split('cat >"$runtime_consumer_root/BoundaryProbe.cs" <<\'EOF\'\n', 1)[1].split('\nEOF', 1)[0]
        for member in (
            "using Chummer.Infrastructure.Owners;",
            "RequestOwnerContextAccessor CreateRequestOwner(OwnerScope authorizedOwner)",
            "authority.TryAcquire(expectedOwner, out lease)",
            "authority.Dispose()",
            "PrivateWorkspaceRuleRuntimeFactory CreatePrivateRuntimeFactory(",
            "string privateScratchRoot, string baseDirectory, string currentDirectory,",
            "new(privateScratchRoot, baseDirectory, currentDirectory, configuredAmendsPath, clock)",
            "PrivateWorkspaceRuleRuntime RestorePrivateRuntime(",
            "factory.Create(authorizedOwner, completeContinuation, explicitlyConfirmed, cancellationToken)",
            "WorkspaceRuleQuestionResult ResolvePrivateRuntime(",
            "runtime.Resolve(expectedOwner, request, cancellationToken)",
            "runtime.OwnerStamp, runtime.WorkspaceId, runtime.ContentRevision,",
            "runtime.SavedRevision, runtime.RestoreReceipt",
            "runtime.Dispose()",
        ):
            with self.subTest(member=member):
                self.assertIn(member, probe)

    def test_isolated_lane_executes_both_private_runtime_regression_classes(self) -> None:
        script = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(encoding="utf-8")
        self.assertIn("\nprivate_runtime_filter='FullyQualifiedName~PrivateWorkspaceRuleRuntimeTests|FullyQualifiedName~RequestOwnerContextLifetimeTests'\n", script)
        invocation = script.split('dotnet test "$consumer_root/Chummer.Tests/Chummer.Tests.csproj"', 1)[1].split('\n\n', 1)[0]
        self.assertIn('$source_input_filter|$private_runtime_filter|$career_magic_filter|$sr6_spell_runtime_filter|$portable_workspace_filter|$natural_recovery_filter|FullyQualifiedName~WorkspaceContinuation', invocation)
        self.assertIn('--no-restore', invocation)

    def test_isolated_consumer_compiles_and_executes_complete_continuation_boundaries(self) -> None:
        script = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(encoding="utf-8")
        probe = script.split('cat >"$runtime_consumer_root/BoundaryProbe.cs" <<\'EOF\'\n', 1)[1].split('\nEOF', 1)[0]
        for member in ("WorkspaceContinuationExportService", "WorkspaceContinuationCodec.Encode",
                       "WorkspaceContinuationRestoreService", "WorkspaceContinuationRestoreReview",
                       "service.Review(originalOwner, candidate)",
                       "service.Confirm(review, explicitlyConfirmed, cancellationToken)",
                       "service.Recover(originalOwner, workspaceId, operationId, admissionDigest)",
                       "IWorkspaceContinuationReadCapability", "IWorkspaceContinuationRestoreCapability"):
            with self.subTest(member=member):
                self.assertIn(member, probe)
        for name in ("WorkspaceContinuation", "WorkspaceImported", "WorkspaceLocalHistoryStoreTests"):
            self.assertIn(f"FullyQualifiedName~{name}", script)

    def test_isolated_lane_executes_owner_and_inventory_probes(self) -> None:
        script = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(encoding="utf-8")
        self.assertIn("for owner_probe in admission scoped inventory; do", script)
        self.assertIn('"-p:RunInventoryProbe=$owner_probe_inventory"', script)
        self.assertIn('--core-root "$consumer_root"', script)
        for member in ("IOwnerContextLeaseAccessor", "OwnerContextStamp",
                       "OwnerBoundCharacterCreationBootstrapService", "OwnerBoundCharacterCreationContactsService",
                       "service.CreateActivation(originalOwner, request)", "service.Confirm(originalOwner, request)",
                       "IWorkspaceStoreInventory", "IOwnerScopedCharacterCreationBootstrapAtomicCreateCapability",
                       "IOwnerScopedWorkspaceAuxiliaryStateAtomicCommitCapability"):
            with self.subTest(member=member):
                self.assertIn(member, script)

    def test_runtime_source_retains_real_sr5_reward_codec_regression(self) -> None:
        def source(path: str) -> str:
            return runtime._run(("git", "show", f"{runtime.SOURCE_COMMIT}:{path}"), cwd=REPO_ROOT)

        self.assertIn('document.PayloadKind is "workspace" or "sr5/chum5-xml"', source(
            "Chummer.Application/Characters/CharacterAfterRunRewardProjector.cs"))
        self.assertIn("Real_sr5_import_envelope_can_preview_commit_and_cold_replay_without_retyping_payload", source(
            "Chummer.Tests/WorkspaceCharacterAfterRunRewardTests.cs"))
        self.assertIn("Codec_support_does_not_accept_foreign_or_noncanonical_envelopes", source(
            "Chummer.Tests/WorkspaceCharacterAfterRunRewardTests.cs"))
        self.assertIn('../Chummer.Rulesets.Sr5/Chummer.Rulesets.Sr5.csproj', source(
            "Chummer.Tests/Chummer.AfterRunReward.Tests.csproj"))

    def test_wizard_recovery_and_reputation_members_are_bound_to_runtime_source(self) -> None:
        for members, count in ((runtime.CREATION_SKILLS_REVIEW_AUTHORITY_PATHS, 9),
                               (runtime.CAREER_REPUTATION_AUTHORITY_PATHS, 12)):
            self.assertEqual(count, len(members))
            self.assertEqual(count, len(set(members)))
            for member in members:
                with self.subTest(member=member):
                    runtime._run(("git", "cat-file", "-e", f"{runtime.SOURCE_COMMIT}:{member}"), cwd=REPO_ROOT)

    def test_package_only_consumer_compiles_current_wizard_api(self) -> None:
        script = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(encoding="utf-8")
        probe = script.split('cat >"$runtime_consumer_root/BoundaryProbe.cs" <<\'EOF\'\n', 1)[1].split('\nEOF', 1)[0]
        for member in ("CharacterCreationSkillsService", "ICharacterCreationSkillsReReviewService",
                       "CharacterCreationSkillsReReviewConfirmRequest", "service.ConfirmReReview(request)",
                       "request.ExplicitlyConfirmed && request.ExplicitlyReviewedChanges",
                       "WorkspaceCharacterCareerReputationService", "ICharacterCareerReputationService",
                       "service.Commit(command, cancellationToken)", "authority.TalentAccess"):
            with self.subTest(member=member):
                self.assertIn(member, probe)

    def test_finalization_members_are_bound_to_runtime_source(self) -> None:
        self.assertEqual((
            "Chummer.Application/Characters/CharacterCreationFinalizationProjector.cs",
            "Chummer.Application/Characters/IOwnerBoundCharacterCreationFinalizationService.cs",
            "Chummer.Application/Characters/OwnerBoundCharacterCreationFinalizationService.cs",
            "Chummer.Contracts/Characters/CharacterCreationFinalizationModels.cs",
            "Chummer.Tests/CharacterCreationFinalizationServiceTests.cs",
            "Chummer.Tests/OwnerBoundCharacterCreationFinalizationServiceTests.cs",
            "Chummer.Tests/Chummer.CreationFinalization.Tests.csproj",
        ), runtime.CREATION_FINALIZATION_AUTHORITY_PATHS)
        self.assertEqual(7, len(set(runtime.CREATION_FINALIZATION_AUTHORITY_PATHS)))
        for member in runtime.CREATION_FINALIZATION_AUTHORITY_PATHS:
            with self.subTest(member=member):
                runtime._run(
                    ("git", "cat-file", "-e", f"{runtime.SOURCE_COMMIT}:{member}"),
                    cwd=REPO_ROOT,
                )

    def test_isolated_lane_compiles_all_owner_finalization_operations_and_runs_real_tests(self) -> None:
        script = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(encoding="utf-8")
        probe = script.split('cat >"$runtime_consumer_root/BoundaryProbe.cs" <<\'EOF\'\n', 1)[1].split('\nEOF', 1)[0]
        self.assertIn("IOwnerBoundCharacterCreationFinalizationService OwnerFinalization(\n"
                      "        OwnerBoundCharacterCreationFinalizationService service) => service;", probe)
        for request, operation in (("Load", "Load"), ("Review", "Review"),
                                   ("Confirm", "Confirm"), ("ReceiptLookup", "LookupReceipt")):
            with self.subTest(operation=operation):
                self.assertIn(
                    "IOwnerBoundCharacterCreationFinalizationService service, OwnerContextStamp owner,\n"
                    f"        CharacterCreationFinalization{request}Request request) "
                    f"=> service.{operation}(owner, request);", probe)
        self.assertIn("finalization_filter='FullyQualifiedName~CharacterCreationFinalizationServiceTests|"
                      "FullyQualifiedName~OwnerBoundCharacterCreationFinalizationServiceTests'", script)
        isolated_test = script.split('dotnet test "$consumer_root/Chummer.Tests/Chummer.Tests.csproj"', 1)[1]
        isolated_test = isolated_test.split("# Execute the actual owner/store regressions", 1)[0]
        self.assertIn('--filter "$local_owner_filter|$finalization_filter|', isolated_test)
        self.assertIn("--logger 'console;verbosity=normal'", isolated_test)
        self.assertNotIn("--no-build", isolated_test)
        project = runtime._run(("git", "show", f"{runtime.SOURCE_COMMIT}:Chummer.Tests/Chummer.CreationFinalization.Tests.csproj"), cwd=REPO_ROOT)
        self.assertIn('<Compile Include="OwnerBoundCharacterCreationFinalizationServiceTests.cs" />', project)

    def test_isolated_lane_runs_prerequisite_and_digest_regression_classes(self) -> None:
        script = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(encoding="utf-8")
        self.assertIn("prerequisite_filter='FullyQualifiedName~CharacterCreationPrerequisiteServiceTests|"
                      "FullyQualifiedName~OwnerBoundCharacterCreationPrerequisiteServiceTests|"
                      "FullyQualifiedName~CharacterCreationPrerequisiteDigestTests|"
                      "FullyQualifiedName~CharacterCreationPriorityRacialTests'", script)
        isolated_test = script.split('dotnet test "$consumer_root/Chummer.Tests/Chummer.Tests.csproj"', 1)[1]
        isolated_test = isolated_test.split("# Execute the actual owner/store regressions", 1)[0]
        self.assertIn('--filter "$local_owner_filter|$finalization_filter|$prerequisite_filter|', isolated_test)
        self.assertNotIn("--no-build", isolated_test)
        project = runtime._run(("git", "show", f"{runtime.SOURCE_COMMIT}:Chummer.Tests/Chummer.CreationFinalization.Tests.csproj"), cwd=REPO_ROOT)
        for name in ("CharacterCreationPrerequisiteServiceTests", "OwnerBoundCharacterCreationPrerequisiteServiceTests",
                     "CharacterCreationFinalizationServiceTests", "OwnerBoundCharacterCreationFinalizationServiceTests",
                     "CharacterCreationPrerequisiteDigestTests"):
            with self.subTest(test_class=name):
                self.assertIn(f'<Compile Include="{name}.cs" />', project)

    def test_after_run_reward_members_are_bound_to_runtime_source(self) -> None:
        self.assertEqual(11, len(runtime.AFTER_RUN_REWARD_AUTHORITY_PATHS))
        self.assertEqual(11, len(set(runtime.AFTER_RUN_REWARD_AUTHORITY_PATHS)))
        self.assertIn("Chummer.Contracts/Characters/CharacterAfterRunRewardContracts.cs",
                      runtime.AFTER_RUN_REWARD_AUTHORITY_PATHS)
        self.assertIn("Chummer.Infrastructure/DependencyInjection/ServiceCollectionExtensions.cs",
                      runtime.AFTER_RUN_REWARD_AUTHORITY_PATHS)
        self.assertIn("Chummer.Tests/CharacterAfterRunSettlementRulesTests.cs",
                      runtime.AFTER_RUN_REWARD_AUTHORITY_PATHS)
        for member in runtime.AFTER_RUN_REWARD_AUTHORITY_PATHS:
            with self.subTest(member=member):
                runtime._run(
                    ("git", "cat-file", "-e", f"{runtime.SOURCE_COMMIT}:{member}"),
                    cwd=REPO_ROOT,
                )

    def test_missing_wizard_source_member_is_fail_closed(self) -> None:
        real_run = runtime._run
        for member in (*runtime.CREATION_SOURCE_INPUT_AUTHORITY_PATHS,
                       *runtime.CREATION_FINALIZATION_AUTHORITY_PATHS,
                       *runtime.AFTER_RUN_REWARD_AUTHORITY_PATHS,
                       *runtime.CREATION_SKILLS_REVIEW_AUTHORITY_PATHS,
                       *runtime.CAREER_REPUTATION_AUTHORITY_PATHS,
                       *runtime.OWNER_ADMISSION_AUTHORITY_PATHS,
                       *runtime.WORKSPACE_CONTINUATION_AUTHORITY_PATHS,
                       *runtime.WORKSPACE_RULE_QUESTION_AUTHORITY_PATHS,
                       *runtime.PRIVATE_WORKSPACE_RUNTIME_AUTHORITY_PATHS):
            def missing_member(command, *, cwd):
                if tuple(command) == ("git", "cat-file", "-e", f"{runtime.SOURCE_COMMIT}:{member}"):
                    raise runtime.RuntimePackagePlaneError("missing anchored semantic member")
                return real_run(command, cwd=cwd)

            with self.subTest(member=member), mock.patch.object(runtime, "_run", side_effect=missing_member):
                with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "missing anchored semantic member"):
                    runtime.validate_repository(REPO_ROOT, self.lock)

    def test_wizard_semantic_drift_cannot_hide_in_recipe(self) -> None:
        real_run = runtime._run
        for member in (*runtime.CREATION_SOURCE_INPUT_AUTHORITY_PATHS,
                       *runtime.CREATION_FINALIZATION_AUTHORITY_PATHS,
                       *runtime.AFTER_RUN_REWARD_AUTHORITY_PATHS,
                       *runtime.CREATION_SKILLS_REVIEW_AUTHORITY_PATHS,
                       *runtime.CAREER_REPUTATION_AUTHORITY_PATHS,
                       *runtime.OWNER_ADMISSION_AUTHORITY_PATHS,
                       *runtime.WORKSPACE_CONTINUATION_AUTHORITY_PATHS,
                       *runtime.WORKSPACE_RULE_QUESTION_AUTHORITY_PATHS,
                       *runtime.PRIVATE_WORKSPACE_RUNTIME_AUTHORITY_PATHS):
            def semantic_drift(command, *, cwd):
                # This fixture represents a changed committed source member,
                # not Git reporting clean conversion of identical raw bytes.
                if tuple(command) in (("git", "diff", "--name-only", runtime.SOURCE_COMMIT),
                                      ("git", "diff", "--name-only", runtime.SOURCE_COMMIT, "HEAD")):
                    return "\n".join((*runtime.ALLOWED_RECIPE_DELTA, member))
                return real_run(command, cwd=cwd)

            with self.subTest(member=member), mock.patch.object(runtime, "_run", side_effect=semantic_drift):
                with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "package recipe delta differs"):
                    runtime.validate_repository(REPO_ROOT, self.lock)

    def test_recipe_delta_requires_all_and_only_the_four_authorized_files(self) -> None:
        self.assertEqual(
            ("eng/runtime-package-plane.lock.json", "scripts/ai/runtime-package-plane.py",
             "scripts/ai/verify-no-siblings-package-plane.sh", "tests/test_runtime_package_plane_authority.py"),
            runtime.ALLOWED_RECIPE_DELTA,
        )
        real_run = runtime._run
        for mutation in ("missing", "extra", "untracked",
                         "Chummer.Application/packages.lock.json",
                         "Chummer.Contracts/packages.lock.json"):
            def altered_delta(command, *, cwd):
                # Keep committed and live recipe mutations aligned. Real Git
                # checkout-only false positives are covered separately below.
                if tuple(command) in (("git", "diff", "--name-only", runtime.SOURCE_COMMIT),
                                      ("git", "diff", "--name-only", runtime.SOURCE_COMMIT, "HEAD")):
                    files = list(runtime.ALLOWED_RECIPE_DELTA)
                    if mutation == "missing":
                        files.pop()
                    if mutation == "extra":
                        files.append("Directory.Build.props")
                    if mutation.endswith("/packages.lock.json"):
                        files.append(mutation)
                    return "\n".join(files)
                if tuple(command) == ("git", "ls-files", "--others", "--exclude-standard"):
                    return "Chummer.Application/unreviewed.cs" if mutation == "untracked" else ""
                return real_run(command, cwd=cwd)

            with self.subTest(mutation=mutation), mock.patch.object(runtime, "_run", side_effect=altered_delta):
                with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "package recipe delta differs"):
                    runtime.validate_repository(REPO_ROOT, self.lock)

    def test_creation_activation_members_are_bound_to_runtime_source(self) -> None:
        self.assertEqual(8, len(runtime.CREATION_ACTIVATION_AUTHORITY_PATHS))
        for member in runtime.CREATION_ACTIVATION_AUTHORITY_PATHS:
            with self.subTest(member=member):
                runtime._run(
                    ("git", "cat-file", "-e", f"{runtime.SOURCE_COMMIT}:{member}"),
                    cwd=REPO_ROOT,
                )

    def test_creation_source_input_members_are_bound_to_runtime_source(self) -> None:
        expected = {
            "Chummer.Application/Characters/ICharacterSourceDataResolverOperationScope.cs",
            "Chummer.Contracts/Characters/CharacterCreationPrerequisiteModels.cs",
            "Chummer.Infrastructure/Xml/CharacterCreationPrerequisiteAuthorityProjector.cs",
            "Chummer.Infrastructure/Xml/FileSystemCharacterSourceDataResolver.cs",
            "Chummer.Tests/CharacterCreationPrerequisiteDigestTests.cs",
            "Chummer.Tests/FileSystemCharacterSourceDataResolverTests.cs",
        }
        self.assertEqual(expected, set(runtime.CREATION_SOURCE_INPUT_AUTHORITY_PATHS))
        self.assertEqual(len(expected), len(runtime.CREATION_SOURCE_INPUT_AUTHORITY_PATHS))
        for member in runtime.CREATION_SOURCE_INPUT_AUTHORITY_PATHS:
            with self.subTest(member=member):
                runtime._run(
                    ("git", "cat-file", "-e", f"{runtime.SOURCE_COMMIT}:{member}"),
                    cwd=REPO_ROOT,
                )

    def test_sdk_archive_authority_is_fail_closed(self) -> None:
        for field, altered_value in (
            ("version", "10.0.104"),
            ("rid", "linux-arm64"),
            ("archive_url", "https://example.invalid/sdk.tar.gz"),
            ("archive_sha512", "0" * 128),
        ):
            with self.subTest(field=field):
                altered = copy.deepcopy(self.lock)
                altered["dotnet_sdk"][field] = altered_value
                with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "SDK is not exact"):
                    runtime.validate_lock_payload(altered)

    def test_runtime_lock_rejects_duplicate_keys(self) -> None:
        with tempfile.TemporaryDirectory(prefix="runtime-lock-duplicate-") as directory:
            path = Path(directory) / "lock.json"
            path.write_text(
                self.lock_path.read_text(encoding="utf-8").replace(
                    "{\n",
                    '{\n  "contract": "ambiguous",\n',
                    1,
                ),
                encoding="utf-8",
            )
            with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "duplicate JSON key"):
                runtime.load_lock(path)

    def test_runtime_lock_rejects_nonfinite_numbers(self) -> None:
        for index, value in enumerate(("NaN", "1e999")):
            with self.subTest(value=value), tempfile.TemporaryDirectory(
                prefix="runtime-lock-nonfinite-"
            ) as directory:
                path = Path(directory) / f"lock-{index}.json"
                path.write_text(
                    self.lock_path.read_text(encoding="utf-8").replace(
                        '"contract": "chummer-core.runtime-package-plane-lock/v1"',
                        f'"contract": {value}',
                        1,
                    ),
                    encoding="utf-8",
                )
                with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "non-finite JSON"):
                    runtime.load_lock(path)

    def test_external_owner_commit_is_fail_closed(self) -> None:
        altered = copy.deepcopy(self.lock)
        altered["external_owner_packages"][0]["commit"] = "0" * 40
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "external owner"):
            runtime.validate_lock_payload(altered)

    def test_package_order_is_fail_closed(self) -> None:
        altered = copy.deepcopy(self.lock)
        altered["packages"][1], altered["packages"][2] = (
            altered["packages"][2],
            altered["packages"][1],
        )
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "order, ownership"):
            runtime.validate_lock_payload(altered)

    def test_direct_dependency_is_fail_closed(self) -> None:
        altered = copy.deepcopy(self.lock)
        altered["packages"][-1]["dependencies"].pop(0)
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "dependencies drifted"):
            runtime.validate_lock_payload(altered)

    def test_third_party_dependency_version_is_fail_closed(self) -> None:
        altered = copy.deepcopy(self.lock)
        altered["third_party_packages"][0]["version"] = "10.0.1"
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "third-party"):
            runtime.validate_lock_payload(altered)

    def test_project_recipe_digest_is_fail_closed(self) -> None:
        altered = copy.deepcopy(self.lock)
        altered["packages"][0]["project_sha256"] = "0" * 64
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "order, ownership"):
            runtime.validate_lock_payload(altered)

    def test_build_authority_byte_drift_is_fail_closed(self) -> None:
        altered = copy.deepcopy(self.lock)
        altered["build_authority_files"][0]["sha256"] = "0" * 64
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "build authority bytes drifted"):
            runtime.validate_repository(REPO_ROOT, altered)

    def test_allowed_recipe_delta_is_fail_closed(self) -> None:
        altered = copy.deepcopy(self.lock)
        altered["allowed_recipe_delta"].pop()
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "allowed package recipe delta"):
            runtime.validate_lock_payload(altered)

    def test_canonicalizer_digest_is_fail_closed(self) -> None:
        altered = copy.deepcopy(self.lock)
        canonicalizer = next(
            row
            for row in altered["build_authority_files"]
            if row["path"] == "scripts/ai/bootstrap-owner-contracts-feed.py"
        )
        canonicalizer["sha256"] = "0" * 64
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "canonicalizer bytes drifted"):
            runtime._canonicalizer(REPO_ROOT, altered)

    def test_gm_normal_project_semantics_cannot_be_exposed(self) -> None:
        gm = runtime.PACKAGE_SPECS[-1]
        root = ET.parse(REPO_ROOT / gm.project).getroot()
        project_reference = next(
            element for element in root.iter() if runtime._local_name(element.tag) == "ProjectReference"
        )
        private_assets = next(
            element
            for element in project_reference
            if runtime._local_name(element.tag) == "PrivateAssets"
        )
        project_reference.remove(private_assets)
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "preserve normal PrivateAssets"):
            runtime._project_dependencies(REPO_ROOT, gm, root)


class RuntimePackageArchiveTests(unittest.TestCase):
    def setUp(self) -> None:
        self.temporary = tempfile.TemporaryDirectory(prefix="runtime-package-plane-test-")
        self.feed = Path(self.temporary.name)
        for package in runtime.PACKAGE_SPECS:
            self._write_package(package)

    def tearDown(self) -> None:
        self.temporary.cleanup()

    @staticmethod
    def _version(dependency: str) -> str:
        external = {row[0]: row[1] for row in runtime.EXTERNAL_OWNER_PACKAGES}
        third_party = dict(runtime.THIRD_PARTY_PACKAGES)
        return external.get(dependency, third_party.get(dependency, runtime.PACKAGE_VERSION))

    def _nuspec(
        self,
        package,
        *,
        dependencies: tuple[str, ...] | None = None,
        source_commit: str | None = None,
        target_framework: str | None = None,
        omit_dependency_group: bool = False,
    ) -> bytes:
        root = ET.Element("package")
        metadata = ET.SubElement(root, "metadata")
        ET.SubElement(metadata, "id").text = package.package_id
        ET.SubElement(metadata, "version").text = runtime.PACKAGE_VERSION
        ET.SubElement(metadata, "license", {"type": "expression"}).text = runtime.LICENSE_EXPRESSION
        ET.SubElement(
            metadata,
            "repository",
            {
                "type": "git",
                "url": runtime.SOURCE_REPOSITORY,
                "commit": source_commit or runtime.SOURCE_COMMIT,
            },
        )
        selected_dependencies = dependencies if dependencies is not None else package.dependencies
        if not omit_dependency_group:
            groups = ET.SubElement(metadata, "dependencies")
            group = ET.SubElement(
                groups,
                "group",
                {"targetFramework": target_framework or runtime.TARGET_FRAMEWORK},
            )
            for dependency in selected_dependencies:
                ET.SubElement(
                    group,
                    "dependency",
                    {
                        "id": dependency,
                        "version": self._version(dependency),
                        "exclude": "Build,Analyzers",
                    },
                )
        return ET.tostring(root, encoding="utf-8", xml_declaration=True)

    def _write_package(
        self,
        package,
        *,
        dependencies: tuple[str, ...] | None = None,
        source_commit: str | None = None,
        target_framework: str | None = None,
        omit_dependency_group: bool = False,
        extra_dll: str | None = None,
        extra_payload: str | None = None,
    ) -> None:
        package_path = self.feed / f"{package.package_id}.{runtime.PACKAGE_VERSION}.nupkg"
        runtime_assemblies = (
            runtime.GM_RUNTIME_ASSEMBLY_PATHS
            if package.package_id == "Chummer.Engine.GmCharacterEdits"
            else (f"lib/net10.0/{package.assembly}",)
        )
        entries = {
            f"{package.package_id}.nuspec": self._nuspec(
                package,
                dependencies=dependencies,
                source_commit=source_commit,
                target_framework=target_framework,
                omit_dependency_group=omit_dependency_group,
            ),
            **{
                assembly: b"immutable-test-assembly"
                for assembly in runtime_assemblies
            },
        }
        if extra_dll is not None:
            entries[f"lib/net10.0/{extra_dll}"] = b"foreign-test-assembly"
        if extra_payload is not None:
            entries[extra_payload] = b"foreign-test-payload"
        with zipfile.ZipFile(package_path, "w", compression=zipfile.ZIP_DEFLATED) as archive:
            for name in sorted(entries, key=lambda value: (value.casefold(), value)):
                archive.writestr(name, entries[name])

    def test_exact_runtime_package_graph_is_accepted(self) -> None:
        rows = runtime.inspect_packages(self.feed)
        self.assertEqual([row["id"] for row in rows], [row.package_id for row in runtime.PACKAGE_SPECS])
        self.assertEqual({row["assembly"] for row in rows}, {row.assembly for row in runtime.PACKAGE_SPECS})

    def test_foreign_gm_runtime_assembly_is_rejected(self) -> None:
        gm = runtime.PACKAGE_SPECS[-1]
        self._write_package(gm, extra_dll="Foreign.dll")
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "assembly set differs"):
            runtime.inspect_packages(self.feed)

    def test_missing_direct_dependency_is_rejected(self) -> None:
        application = runtime.PACKAGE_SPECS[1]
        self._write_package(application, dependencies=application.dependencies[:-1])
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "dependency closure"):
            runtime.inspect_packages(self.feed)

    def test_foreign_runtime_payload_is_rejected(self) -> None:
        application = runtime.PACKAGE_SPECS[1]
        self._write_package(application, extra_payload="runtimes/linux/native/foreign.so")
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "unapproved package payloads"):
            runtime.inspect_packages(self.feed)

    def test_wrong_source_commit_is_rejected(self) -> None:
        application = runtime.PACKAGE_SPECS[1]
        self._write_package(application, source_commit="0" * 40)
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "source provenance"):
            runtime.inspect_packages(self.feed)

    def test_wrong_dependency_framework_is_rejected(self) -> None:
        application = runtime.PACKAGE_SPECS[1]
        self._write_package(application, target_framework="net9.0")
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "dependency closure"):
            runtime.inspect_packages(self.feed)

    def test_contracts_empty_net10_group_is_required(self) -> None:
        contracts = runtime.PACKAGE_SPECS[0]
        self._write_package(contracts, omit_dependency_group=True)
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "dependency closure"):
            runtime.inspect_packages(self.feed)

    def test_inventory_binds_every_package_byte(self) -> None:
        inventory = runtime.inventory_payload(REPO_ROOT, REPO_ROOT / "eng/runtime-package-plane.lock.json", self.feed)
        runtime._atomic_json(self.feed / runtime.INVENTORY_NAME, inventory)
        digest = runtime.validate_inventory(
            REPO_ROOT,
            REPO_ROOT / "eng/runtime-package-plane.lock.json",
            self.feed,
        )
        self.assertRegex(digest, r"^[0-9a-f]{64}$")
        inventory["packages"][0]["sha256"] = "0" * 64
        runtime._atomic_json(self.feed / runtime.INVENTORY_NAME, inventory)
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "stale or altered"):
            runtime.validate_inventory(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
            )

    def _execute_late_receipt_validator(self, mutation: str | None = None, *, source_mode: str = "declared-source") -> dict:
        self._write_inventory_and_receipt()
        inventory_path = self.feed / runtime.INVENTORY_NAME
        inventory = json.loads(inventory_path.read_bytes())
        owner_lock_path = REPO_ROOT / "eng/package-plane.lock.json"
        owner_lock = json.loads(owner_lock_path.read_bytes())
        consumer = self.feed / "receipt-consumer"
        package_root = self.feed / "isolated-cache"
        package_root.mkdir(exist_ok=True)
        libraries = {
            f"{row['id']}/{row['version']}": {"type": "package"}
            for row in inventory["packages"]
        }
        libraries.update({
            f"{row['id']}/{owner_lock['package_version']}": {"type": "package"}
            for row in owner_lock["packages"] if row["id"] != "Chummer.Engine.Contracts"
        })
        assets = {"packageFolders": {str(package_root): {}}, "libraries": libraries}
        runtime_assets = self.feed / "runtime-consumer.assets.json"
        runtime._atomic_json(runtime_assets, assets)
        runtime._atomic_json(consumer / "obj/project.assets.json", assets)
        candidate_path = self.feed / runtime.CANDIDATE_ENGINE_INVENTORY_NAME
        gm_path = self.feed / runtime.CANDIDATE_GM_INVENTORY_NAME
        if mutation:
            target = {"engine": candidate_path, "gm": gm_path, "runtime": inventory_path}[mutation.split("_")[0]]
            changed = json.loads(target.read_bytes())
            field = mutation.split("_", 1)[1]
            if field in ("id", "version", "commit"):
                changed["package"][field] = "foreign" if field != "commit" else "0" * 40
            elif field == "source":
                changed["runtime_source_commit"] = "0" * 40
            elif field == "package_version":
                changed["package_version"] = "foreign"
            runtime._atomic_json(target, changed)
        verifier = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(encoding="utf-8")
        source = verifier.rsplit("<<'PY'\n", 1)[1].split("\nPY\n", 1)[0]
        version = re.search(r'^candidate_version="([^"]+)"$', verifier, re.MULTILINE).group(1)
        source_commit = re.search(r'^runtime_source_commit="([^"]+)"$', verifier, re.MULTILINE).group(1)
        receipt_path = self.feed / "executed-no-siblings-receipt.json"
        arguments = ["late-receipt-validator", str(consumer), str(package_root), str(owner_lock_path),
                     str(self.feed / runtime.OWNER_INVENTORY_NAME), str(candidate_path), str(gm_path),
                     str(inventory_path), str(runtime_assets), str(self.feed), str(receipt_path),
                     version, source_commit, source_mode]
        with mock.patch.object(sys, "argv", arguments), mock.patch(
            "subprocess.check_output", return_value=inventory["package_recipe_commit"] + "\n"
        ) as head, mock.patch("sys.stdout", new_callable=io.StringIO):
            exec(compile(source, "verify-no-siblings-package-plane.sh:late-receipt", "exec"), {})
        head.assert_called_once_with(["git", "-C", str(consumer), "rev-parse", "HEAD"], text=True)
        return json.loads(receipt_path.read_bytes())

    def test_real_late_receipt_validator_accepts_the_packed_candidate_authority(self) -> None:
        receipt = self._execute_late_receipt_validator()
        self.assertEqual("chummer-core.no-siblings-package-plane/v3", receipt["contract"])
        self.assertEqual("pass", receipt["status"])
        self.assertEqual(runtime.SOURCE_COMMIT, receipt["runtime_source_commit"])
        self.assertEqual(runtime.PACKAGE_VERSION, receipt["candidate_package_version"])

    def test_real_late_receipt_validator_rejects_wrong_candidate_or_source(self) -> None:
        for mutation in ("engine_id", "engine_version", "engine_commit", "engine_source",
                         "gm_version", "gm_commit", "gm_source", "runtime_source", "runtime_package_version"):
            with self.subTest(mutation=mutation):
                with self.assertRaises(SystemExit):
                    self._execute_late_receipt_validator(mutation)
                self.assertFalse((self.feed / "executed-no-siblings-receipt.json").exists())

    def _write_inventory_and_receipt(self) -> tuple[Path, dict]:
        lock_path = REPO_ROOT / "eng/runtime-package-plane.lock.json"
        inventory = runtime.inventory_payload(REPO_ROOT, lock_path, self.feed)
        inventory_path = self.feed / runtime.INVENTORY_NAME
        runtime._atomic_json(inventory_path, inventory)
        inventory_sha256 = hashlib.sha256(inventory_path.read_bytes()).hexdigest()
        owner_lock_path = REPO_ROOT / "eng/package-plane.lock.json"
        owner_lock_bytes = owner_lock_path.read_bytes()
        owner_lock = json.loads(owner_lock_bytes)
        owner_rows = []
        for spec in owner_lock["packages"]:
            file_name = f"{spec['id']}.{owner_lock['package_version']}.nupkg"
            package_path = self.feed / file_name
            package_path.write_bytes(f"owner-package:{spec['id']}".encode("utf-8"))
            owner_rows.append(
                {
                    "id": spec["id"],
                    "version": owner_lock["package_version"],
                    "repository": spec["repository"],
                    "commit": spec["commit"],
                    "project": spec["project"],
                    "file_name": file_name,
                    "sha256": hashlib.sha256(package_path.read_bytes()).hexdigest(),
                    "size_bytes": package_path.stat().st_size,
                }
            )
        owner_inventory = {
            "contract": "chummer-core.owner-contract-package-inventory/v1",
            "package_plane_lock_sha256": hashlib.sha256(owner_lock_bytes).hexdigest(),
            "package_version": owner_lock["package_version"],
            "packages": owner_rows,
        }
        owner_inventory_path = self.feed / runtime.OWNER_INVENTORY_NAME
        runtime._atomic_json(owner_inventory_path, owner_inventory)
        candidate_engine_path = self.feed / runtime.CANDIDATE_ENGINE_INVENTORY_NAME
        candidate_gm_path = self.feed / runtime.CANDIDATE_GM_INVENTORY_NAME
        runtime_rows = {row["id"]: row for row in inventory["packages"]}
        candidate_engine_row = runtime_rows["Chummer.Engine.Contracts"]
        candidate_gm_row = runtime_rows["Chummer.Engine.GmCharacterEdits"]
        runtime._atomic_json(
            candidate_engine_path,
            {
                "contract": "chummer-core.candidate-engine-contract-package-inventory/v2",
                "role": "current_core_candidate",
                "runtime_source_commit": runtime.SOURCE_COMMIT,
                "package_recipe_commit": inventory["package_recipe_commit"],
                "package": {
                    "id": candidate_engine_row["id"],
                    "version": candidate_engine_row["version"],
                    "repository": candidate_engine_row["repository"],
                    "commit": candidate_engine_row["source_commit"],
                    "project": candidate_engine_row["project"],
                    "file_name": candidate_engine_row["file_name"],
                    "sha256": candidate_engine_row["sha256"],
                    "size_bytes": candidate_engine_row["size_bytes"],
                },
            },
        )
        runtime._atomic_json(
            candidate_gm_path,
            {
                "contract": "chummer-core.candidate-gm-edit-runtime-package-inventory/v2",
                "role": "current_core_candidate",
                "runtime_source_commit": runtime.SOURCE_COMMIT,
                "package_recipe_commit": inventory["package_recipe_commit"],
                "package": {
                    "id": candidate_gm_row["id"],
                    "version": candidate_gm_row["version"],
                    "repository": candidate_gm_row["repository"],
                    "commit": candidate_gm_row["source_commit"],
                    "project": candidate_gm_row["project"],
                    "file_name": candidate_gm_row["file_name"],
                    "sha256": candidate_gm_row["sha256"],
                    "size_bytes": candidate_gm_row["size_bytes"],
                    "runtime_assemblies": list(runtime.GM_RUNTIME_ASSEMBLY_PATHS),
                },
            },
        )
        locked_rows = [
            {
                "id": row["id"],
                "version": row["version"],
                "sha256": row["sha256"],
                "size_bytes": row["size_bytes"],
                "role": (
                    "locked_engine_baseline_not_selected"
                    if row["id"] == "Chummer.Engine.Contracts"
                    else "locked_owner_dependency"
                ),
            }
            for row in owner_rows
        ]
        resolved_rows = [
            *(dict(row, role="current_core_runtime_candidate") for row in inventory["packages"]),
            *(
                {
                    "id": row["id"],
                    "version": row["version"],
                    "sha256": row["sha256"],
                    "size_bytes": row["size_bytes"],
                    "role": "locked_owner_dependency",
                }
                for row in owner_rows
                if row["id"] != "Chummer.Engine.Contracts"
            ),
        ]
        receipt = {
            "contract": "chummer-core.no-siblings-package-plane/v3",
            "generated_at_utc": "2026-08-24T12:00:00Z",
            "status": "pass",
            "core_commit": inventory["package_recipe_commit"],
            "package_plane_lock_sha256": hashlib.sha256(owner_lock_bytes).hexdigest(),
            "package_inventory_sha256": hashlib.sha256(owner_inventory_path.read_bytes()).hexdigest(),
            "candidate_package_inventory_sha256": hashlib.sha256(candidate_engine_path.read_bytes()).hexdigest(),
            "candidate_runtime_package_inventory_sha256": hashlib.sha256(candidate_gm_path.read_bytes()).hexdigest(),
            "runtime_package_inventory_sha256": inventory_sha256,
            "runtime_package_plane_lock_sha256": inventory["package_plane_lock_sha256"],
            "runtime_source_commit": inventory["runtime_source_commit"],
            "package_recipe_commit": inventory["package_recipe_commit"],
            "package_version": owner_lock["package_version"],
            "candidate_package_version": inventory["package_version"],
            "locked_packages": locked_rows,
            "no_sibling_directories": True,
            "isolated_package_cache": True,
            "package_source_mapping": {
                "Chummer.*": "locked-owner-contracts",
                "other": "https://api.nuget.org/v3/index.json",
            },
            "normal_local_engine_dependency_graph": "pass",
            "build": "pass",
            "package_plane_runtime_test": "pass",
            "local_owner_isolation_tests": "pass",
            "candidate_engine_contract_pack": "pass",
            "candidate_gm_edit_runtime_pack": "pass",
            "candidate_gm_edit_runtime_consumer": "pass",
            "eight_package_runtime_plane": "pass",
            "resolved_owner_contracts": resolved_rows,
        }
        receipt_path = self.feed / "source-receipt.json"
        runtime._atomic_json(receipt_path, receipt)
        return receipt_path, receipt

    def _assert_pre_final_file_mutation_rejected(
        self,
        relative_name: str,
        *,
        same_size: bool,
        suffix: str,
    ) -> None:
        receipt_path, _ = self._write_inventory_and_receipt()
        export_dir = self.feed / f"stable-read-{suffix}"

        def mutate_exported_file() -> None:
            target = export_dir / relative_name
            original = target.read_bytes()
            if same_size:
                replacement = bytes((original[0] ^ 0xFF,)) + original[1:]
            else:
                replacement = original + b"changed-size"
            target.write_bytes(replacement)

        with self.assertRaisesRegex(
            runtime.RuntimePackagePlaneError,
            "identity differs from authority|stable byte authority differs",
        ):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                export_dir,
                _before_final_reopen=mutate_exported_file,
            )

    def test_export_bundle_contains_only_exact_digest_bound_members(self) -> None:
        receipt_path, _ = self._write_inventory_and_receipt()
        (self.feed / "unrelated-owner-package.nupkg").write_bytes(b"must-not-export")
        export_dir = self.feed / "export"
        inventory_digest, receipt_digest = runtime.export_bundle(
            REPO_ROOT,
            REPO_ROOT / "eng/runtime-package-plane.lock.json",
            self.feed,
            receipt_path,
            export_dir,
        )
        self.assertRegex(inventory_digest, r"^[0-9a-f]{64}$")
        self.assertRegex(receipt_digest, r"^[0-9a-f]{64}$")
        observed = {
            path.relative_to(export_dir).as_posix()
            for path in export_dir.rglob("*")
            if path.is_file()
        }
        expected = {
            runtime.INVENTORY_NAME,
            "runtime-package-plane.lock.json",
            "no-siblings.v3.receipt.json",
            *(
                f"packages/{package.package_id}.{runtime.PACKAGE_VERSION}.nupkg"
                for package in runtime.PACKAGE_SPECS
            ),
        }
        self.assertEqual(observed, expected)

    def test_export_rejects_existing_destination(self) -> None:
        receipt_path, _ = self._write_inventory_and_receipt()
        export_dir = self.feed / "existing-export"
        export_dir.mkdir()
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "must not already exist"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                export_dir,
            )

    def test_export_rejects_stale_receipt(self) -> None:
        receipt_path, receipt = self._write_inventory_and_receipt()
        receipt["runtime_package_inventory_sha256"] = "0" * 64
        runtime._atomic_json(receipt_path, receipt)
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "receipt field is stale"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                self.feed / "stale-receipt-export",
            )

    def test_export_rejects_truncated_v3_receipt(self) -> None:
        receipt_path, receipt = self._write_inventory_and_receipt()
        receipt.pop("isolated_package_cache")
        runtime._atomic_json(receipt_path, receipt)
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "v3 receipt is required"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                self.feed / "truncated-receipt-export",
            )

    def test_export_rejects_foreign_resolved_owner_row(self) -> None:
        receipt_path, receipt = self._write_inventory_and_receipt()
        receipt["resolved_owner_contracts"].append(
            {
                "id": "Chummer.Foreign.Contracts",
                "version": "1.0.0",
                "sha256": "0" * 64,
                "size_bytes": 1,
                "role": "locked_owner_dependency",
            }
        )
        runtime._atomic_json(receipt_path, receipt)
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "resolved package rows"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                self.feed / "foreign-row-export",
            )

    def test_export_rejects_false_or_foreign_v3_claims(self) -> None:
        mutations = (
            ("no_sibling_directories", False),
            ("isolated_package_cache", False),
            (
                "package_source_mapping",
                {"Chummer.*": "nuget.org", "other": "https://api.nuget.org/v3/index.json"},
            ),
            (
                "package_source_mapping",
                {"Chummer.*": "locked-owner-contracts", "other": "offline-packages"},
            ),
            ("build", "skipped"),
        )
        for index, (key, value) in enumerate(mutations):
            with self.subTest(key=key):
                receipt_path, receipt = self._write_inventory_and_receipt()
                receipt[key] = value
                runtime._atomic_json(receipt_path, receipt)
                with self.assertRaisesRegex(
                    runtime.RuntimePackagePlaneError,
                    "receipt field is stale|verifier claim is invalid",
                ):
                    runtime.export_bundle(
                        REPO_ROOT,
                        REPO_ROOT / "eng/runtime-package-plane.lock.json",
                        self.feed,
                        receipt_path,
                        self.feed / f"foreign-claim-export-{index}",
                    )

    def test_receipt_producer_reports_the_selected_source_mode(self) -> None:
        for mode, other in (("declared-source", "https://api.nuget.org/v3/index.json"),
                            ("offline", "offline-packages")):
            with self.subTest(mode=mode):
                receipt = self._execute_late_receipt_validator(source_mode=mode)
                self.assertEqual({"Chummer.*": "locked-owner-contracts", "other": other},
                                 receipt["package_source_mapping"])

    def test_offline_receipt_requires_explicit_matching_validation_mode(self) -> None:
        receipt_path, receipt = self._write_inventory_and_receipt()
        receipt["package_source_mapping"]["other"] = "offline-packages"
        runtime._atomic_json(receipt_path, receipt)
        with mock.patch.dict(os.environ, {"CHUMMER_PACKAGE_PLANE_SOURCE_MODE": "offline"}):
            runtime.export_bundle(
                REPO_ROOT, REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed, receipt_path, self.feed / "offline-export",
            )

    def test_offline_mode_preserves_foreign_mapping_refusal(self) -> None:
        for index, mapping in enumerate((
            {"Chummer.*": "locked-owner-contracts", "other": "https://api.nuget.org/v3/index.json"},
            {"Chummer.*": "locked-owner-contracts", "other": "https://foreign.invalid/index.json"},
            {"Chummer.*": "offline-packages", "other": "offline-packages"},
            {"Chummer.*": "locked-owner-contracts", "other": "/arbitrary/feed"},
        )):
            with self.subTest(mapping=mapping):
                receipt_path, receipt = self._write_inventory_and_receipt()
                receipt["package_source_mapping"] = mapping
                runtime._atomic_json(receipt_path, receipt)
                with mock.patch.dict(os.environ, {"CHUMMER_PACKAGE_PLANE_SOURCE_MODE": "offline"}), self.assertRaisesRegex(
                    runtime.RuntimePackagePlaneError, "receipt field is stale"
                ):
                    runtime.export_bundle(
                        REPO_ROOT, REPO_ROOT / "eng/runtime-package-plane.lock.json",
                        self.feed, receipt_path, self.feed / f"foreign-offline-{index}",
                    )

    def test_receipt_validation_rejects_unknown_configured_mode(self) -> None:
        receipt_path, _ = self._write_inventory_and_receipt()
        with mock.patch.dict(os.environ, {"CHUMMER_PACKAGE_PLANE_SOURCE_MODE": "foreign"}), self.assertRaisesRegex(
            runtime.RuntimePackagePlaneError, "unsupported package-plane source mode"
        ):
            runtime.export_bundle(
                REPO_ROOT, REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed, receipt_path, self.feed / "unknown-mode",
            )

    def test_export_rejects_case_colliding_package_source(self) -> None:
        receipt_path, _ = self._write_inventory_and_receipt()
        package = runtime.PACKAGE_SPECS[0]
        source = self.feed / f"{package.package_id}.{runtime.PACKAGE_VERSION}.nupkg"
        collision = self.feed / source.name.lower()
        collision.write_bytes(source.read_bytes())
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "exactly one"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                self.feed / "collision-export",
            )

    def test_export_rejects_symlinked_parent_component(self) -> None:
        receipt_path, _ = self._write_inventory_and_receipt()
        real_parent = self.feed / "real-export-parent"
        real_parent.mkdir()
        linked_parent = self.feed / "linked-export-parent"
        linked_parent.symlink_to(real_parent, target_is_directory=True)
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "symlink component"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                linked_parent / "bundle",
            )

    def test_export_rejects_parent_swapped_after_open(self) -> None:
        receipt_path, _ = self._write_inventory_and_receipt()
        export_parent = self.feed / "swappable-export-parent"
        moved_parent = self.feed / "original-export-parent"
        export_parent.mkdir()

        def swap_parent() -> None:
            export_parent.rename(moved_parent)
            export_parent.mkdir()

        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "parent changed"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                export_parent / "bundle",
                _after_parent_open=swap_parent,
            )
        self.assertFalse((export_parent / "bundle").exists())

    def test_export_rejects_export_directory_swapped_after_fsync(self) -> None:
        receipt_path, _ = self._write_inventory_and_receipt()
        export_parent = self.feed / "export-child-swap-parent"
        export_parent.mkdir()
        export_dir = export_parent / "bundle"
        moved_export = export_parent / "held-bundle"

        def swap_export() -> None:
            export_dir.rename(moved_export)
            export_dir.mkdir()
            (export_dir / "attacker.txt").write_text("substituted", encoding="utf-8")

        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "export directory changed"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                export_dir,
                _before_final_reopen=swap_export,
            )
        self.assertEqual([path.name for path in export_dir.iterdir()], ["attacker.txt"])

    def test_export_rejects_packages_directory_swapped_after_fsync(self) -> None:
        receipt_path, _ = self._write_inventory_and_receipt()
        export_dir = self.feed / "packages-child-swap-bundle"
        moved_packages = self.feed / "held-packages"

        def swap_packages() -> None:
            packages = export_dir / "packages"
            packages.rename(moved_packages)
            packages.mkdir()
            (packages / "attacker.nupkg").write_bytes(b"substituted")

        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "packages directory changed"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                export_dir,
                _before_final_reopen=swap_packages,
            )

    def test_export_stable_read_rejects_same_size_package_mutation(self) -> None:
        package = runtime.PACKAGE_SPECS[0]
        self._assert_pre_final_file_mutation_rejected(
            f"packages/{package.package_id}.{runtime.PACKAGE_VERSION}.nupkg",
            same_size=True,
            suffix="package-same-size",
        )

    def test_export_stable_read_rejects_changed_size_package_mutation(self) -> None:
        package = runtime.PACKAGE_SPECS[0]
        self._assert_pre_final_file_mutation_rejected(
            f"packages/{package.package_id}.{runtime.PACKAGE_VERSION}.nupkg",
            same_size=False,
            suffix="package-changed-size",
        )

    def test_export_stable_read_rejects_root_authority_mutations(self) -> None:
        names = (
            runtime.INVENTORY_NAME,
            "runtime-package-plane.lock.json",
            "no-siblings.v3.receipt.json",
        )
        for name in names:
            for same_size in (True, False):
                with self.subTest(name=name, same_size=same_size):
                    self._assert_pre_final_file_mutation_rejected(
                        name,
                        same_size=same_size,
                        suffix=f"{name}-{same_size}".replace(".", "-"),
                    )

    def test_export_stable_read_rejects_hardlinked_package(self) -> None:
        receipt_path, _ = self._write_inventory_and_receipt()
        export_dir = self.feed / "stable-read-hardlink"
        package = runtime.PACKAGE_SPECS[0]
        relative_name = (
            f"packages/{package.package_id}.{runtime.PACKAGE_VERSION}.nupkg"
        )

        def hardlink_exported_file() -> None:
            target = export_dir / relative_name
            held = self.feed / "held-hardlink-package.nupkg"
            target.rename(held)
            target.hardlink_to(held)

        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "identity differs"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                export_dir,
                _before_final_reopen=hardlink_exported_file,
            )

    def test_export_rejects_noncanonical_dotdot_parent(self) -> None:
        receipt_path, _ = self._write_inventory_and_receipt()
        hop = self.feed / "hop"
        hop.mkdir()
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "canonical absolute path"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                hop / ".." / "dotdot-bundle",
            )

    def test_export_rejects_self_consistent_arbitrary_candidate_inventory(self) -> None:
        receipt_path, receipt = self._write_inventory_and_receipt()
        candidate_path = self.feed / runtime.CANDIDATE_ENGINE_INVENTORY_NAME
        runtime._atomic_json(candidate_path, {"candidate": "engine"})
        receipt["candidate_package_inventory_sha256"] = hashlib.sha256(
            candidate_path.read_bytes()
        ).hexdigest()
        runtime._atomic_json(receipt_path, receipt)
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "schema or authority differs"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                self.feed / "arbitrary-candidate-export",
            )

    def test_export_rejects_wrong_gm_runtime_assembly_authority(self) -> None:
        receipt_path, receipt = self._write_inventory_and_receipt()
        candidate_path = self.feed / runtime.CANDIDATE_GM_INVENTORY_NAME
        candidate = json.loads(candidate_path.read_text(encoding="utf-8"))
        candidate["package"]["runtime_assemblies"] = ["lib/net10.0/Foreign.dll"]
        runtime._atomic_json(candidate_path, candidate)
        receipt["candidate_runtime_package_inventory_sha256"] = hashlib.sha256(
            candidate_path.read_bytes()
        ).hexdigest()
        runtime._atomic_json(receipt_path, receipt)
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "schema or authority differs"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                self.feed / "wrong-gm-assembly-export",
            )

    def test_duplicate_key_receipt_is_rejected(self) -> None:
        receipt_path, _ = self._write_inventory_and_receipt()
        receipt_path.write_text(
            receipt_path.read_text(encoding="utf-8").replace(
                "{\n",
                '{\n  "status": "fail",\n',
                1,
            ),
            encoding="utf-8",
        )
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "duplicate JSON key"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                self.feed / "duplicate-receipt-export",
            )

    def test_duplicate_key_owner_inventory_is_rejected_even_when_receipt_hash_matches(self) -> None:
        receipt_path, receipt = self._write_inventory_and_receipt()
        owner_inventory_path = self.feed / runtime.OWNER_INVENTORY_NAME
        owner_inventory_path.write_text(
            owner_inventory_path.read_text(encoding="utf-8").replace(
                "{\n",
                '{\n  "contract": "ambiguous",\n',
                1,
            ),
            encoding="utf-8",
        )
        receipt["package_inventory_sha256"] = hashlib.sha256(
            owner_inventory_path.read_bytes()
        ).hexdigest()
        runtime._atomic_json(receipt_path, receipt)
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "duplicate JSON key"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                self.feed / "duplicate-owner-inventory-export",
            )

    def test_duplicate_key_candidate_inventory_is_rejected(self) -> None:
        receipt_path, receipt = self._write_inventory_and_receipt()
        candidate_path = self.feed / runtime.CANDIDATE_ENGINE_INVENTORY_NAME
        candidate_path.write_text(
            candidate_path.read_text(encoding="utf-8").replace(
                "{\n",
                '{\n  "role": "ambiguous",\n',
                1,
            ),
            encoding="utf-8",
        )
        receipt["candidate_package_inventory_sha256"] = hashlib.sha256(
            candidate_path.read_bytes()
        ).hexdigest()
        runtime._atomic_json(receipt_path, receipt)
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "duplicate JSON key"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                self.feed / "duplicate-candidate-export",
            )

    def test_duplicate_key_runtime_inventory_is_rejected(self) -> None:
        receipt_path, _ = self._write_inventory_and_receipt()
        inventory_path = self.feed / runtime.INVENTORY_NAME
        inventory_path.write_text(
            inventory_path.read_text(encoding="utf-8").replace(
                "{\n",
                '{\n  "contract": "ambiguous",\n',
                1,
            ),
            encoding="utf-8",
        )
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "duplicate JSON key"):
            runtime.export_bundle(
                REPO_ROOT,
                REPO_ROOT / "eng/runtime-package-plane.lock.json",
                self.feed,
                receipt_path,
                self.feed / "duplicate-runtime-inventory-export",
            )

    def test_duplicate_key_owner_lock_is_rejected(self) -> None:
        receipt_path, receipt = self._write_inventory_and_receipt()
        fake_repo = self.feed / "fake-owner-lock-repo"
        (fake_repo / "eng").mkdir(parents=True)
        owner_lock_path = fake_repo / "eng/package-plane.lock.json"
        owner_lock_path.write_text(
            (REPO_ROOT / "eng/package-plane.lock.json").read_text(encoding="utf-8").replace(
                "{\n",
                '{\n  "contract": "ambiguous",\n',
                1,
            ),
            encoding="utf-8",
        )
        owner_lock_sha256 = hashlib.sha256(owner_lock_path.read_bytes()).hexdigest()
        owner_inventory_path = self.feed / runtime.OWNER_INVENTORY_NAME
        owner_inventory = json.loads(owner_inventory_path.read_text(encoding="utf-8"))
        owner_inventory["package_plane_lock_sha256"] = owner_lock_sha256
        runtime._atomic_json(owner_inventory_path, owner_inventory)
        receipt["package_plane_lock_sha256"] = owner_lock_sha256
        receipt["package_inventory_sha256"] = hashlib.sha256(
            owner_inventory_path.read_bytes()
        ).hexdigest()
        runtime._atomic_json(receipt_path, receipt)
        runtime_inventory_path = self.feed / runtime.INVENTORY_NAME
        runtime_inventory = json.loads(runtime_inventory_path.read_text(encoding="utf-8"))
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "duplicate JSON key"):
            runtime._validate_receipt(
                fake_repo,
                self.feed,
                receipt_path,
                runtime_inventory,
                hashlib.sha256(runtime_inventory_path.read_bytes()).hexdigest(),
            )


class SdkArchiveAuthorityTests(unittest.TestCase):
    def setUp(self) -> None:
        self.temporary = tempfile.TemporaryDirectory(prefix="sdk-archive-authority-test-")
        self.root = Path(self.temporary.name)

    def tearDown(self) -> None:
        self.temporary.cleanup()

    def _archive(self, members: tuple[tuple[str, bytes], ...]) -> tuple[Path, str]:
        path = self.root / "sdk.tar.gz"
        with tarfile.open(path, mode="w:gz") as archive:
            for name, payload in members:
                info = tarfile.TarInfo(name)
                info.size = len(payload)
                info.mode = 0o755 if name == "dotnet" else 0o644
                archive.addfile(info, io.BytesIO(payload))
        return path, hashlib.sha512(path.read_bytes()).hexdigest()

    def _destination(self, name: str = "sdk-root") -> Path:
        return self.root / name

    def test_exact_archive_extracts_from_same_hashed_descriptor(self) -> None:
        archive, digest = self._archive((("dotnet", b"digest-bound-sdk"),))
        destination = self._destination()
        runtime._extract_digest_bound_tar_gz(archive, destination, digest)
        self.assertEqual((destination / "dotnet").read_bytes(), b"digest-bound-sdk")

    def test_wrong_archive_digest_is_rejected_before_extraction(self) -> None:
        archive, _ = self._archive((("dotnet", b"wrong-digest"),))
        destination = self._destination()
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "SHA-512"):
            runtime._extract_digest_bound_tar_gz(archive, destination, "0" * 128)
        self.assertFalse(destination.exists())

    def test_parent_traversal_member_is_rejected(self) -> None:
        archive, digest = self._archive((("../escape", b"hostile"),))
        destination = self._destination()
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "unsafe SDK archive member"):
            runtime._extract_digest_bound_tar_gz(archive, destination, digest)
        self.assertFalse((self.root / "escape").exists())

    def test_case_colliding_members_are_rejected(self) -> None:
        archive, digest = self._archive((("sdk/A.dll", b"a"), ("sdk/a.dll", b"b")))
        destination = self._destination()
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "duplicate SDK archive member"):
            runtime._extract_digest_bound_tar_gz(archive, destination, digest)

    def test_source_inode_overwrite_after_snapshot_cannot_change_extracted_bytes(self) -> None:
        archive, digest = self._archive((("dotnet", b"digest-bound-sdk"),))
        replacement = self.root / "replacement.tar.gz"
        with tarfile.open(replacement, mode="w:gz") as stream:
            info = tarfile.TarInfo("attacker-tool")
            payload = b"unhashed replacement"
            info.size = len(payload)
            stream.addfile(info, io.BytesIO(payload))
        destination = self._destination()

        runtime._extract_digest_bound_tar_gz(
            archive,
            destination,
            digest,
            _after_snapshot=lambda: archive.write_bytes(replacement.read_bytes()),
        )

        self.assertEqual((destination / "dotnet").read_bytes(), b"digest-bound-sdk")
        self.assertFalse((destination / "attacker-tool").exists())

    def test_destination_swap_after_open_is_rejected_and_cannot_redirect_extraction(self) -> None:
        archive, digest = self._archive((("dotnet", b"digest-bound-sdk"),))
        destination = self._destination()
        moved = self.root / "held-sdk-root"
        external = self.root / "external-sdk-root"
        external.mkdir()

        def swap_destination() -> None:
            destination.rename(moved)
            destination.symlink_to(external, target_is_directory=True)

        with self.assertRaisesRegex(
            runtime.RuntimePackagePlaneError,
            "extraction directory changed",
        ):
            runtime._extract_digest_bound_tar_gz(
                archive,
                destination,
                digest,
                _after_destination_open=swap_destination,
            )
        self.assertEqual(list(external.iterdir()), [])
        self.assertEqual((moved / "dotnet").read_bytes(), b"digest-bound-sdk")

    def test_precreated_sdk_destination_is_rejected(self) -> None:
        archive, digest = self._archive((("dotnet", b"digest-bound-sdk"),))
        destination = self._destination()
        destination.mkdir()
        with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "must not already exist"):
            runtime._extract_digest_bound_tar_gz(archive, destination, digest)

    def test_sdk_snapshot_has_a_hard_size_bound(self) -> None:
        archive, digest = self._archive((("dotnet", b"two-bytes"),))
        original_limit = runtime.SDK_ARCHIVE_MAX_BYTES
        runtime.SDK_ARCHIVE_MAX_BYTES = 1
        try:
            with self.assertRaisesRegex(runtime.RuntimePackagePlaneError, "bounded snapshot"):
                runtime._extract_digest_bound_tar_gz(
                    archive,
                    self._destination(),
                    digest,
                )
        finally:
            runtime.SDK_ARCHIVE_MAX_BYTES = original_limit


class RuntimePackageWorkflowTests(unittest.TestCase):
    @staticmethod
    def workflow_jobs() -> tuple[str, str, str]:
        workflow = (REPO_ROOT / ".github/workflows/package-plane.yml").read_text(
            encoding="utf-8"
        )
        source, rest = workflow.split("  source-regressions:\n", 1)[1].split(
            "  no-siblings:\n", 1
        )
        consumer, publisher = rest.split(
            "  publish-public-runtime-package-handoff:\n", 1
        )
        return source, consumer, publisher

    def test_source_and_consumer_have_independent_job_budgets(self) -> None:
        source, consumer, publisher = self.workflow_jobs()
        for job, minutes in ((source, 45), (consumer, 75)):
            with self.subTest(job=job[:80]):
                self.assertIn(f"    timeout-minutes: {minutes}\n", job)
                self.assertNotIn("continue-on-error", job)
                self.assertIn("ref: ${{ github.sha }}", job)
                self.assertIn("persist-credentials: false", job)
                self.assertIn(runtime.SDK_ARCHIVE_SHA512, job)
                self.assertIn("--extract-sdk-archive", job)
                self.assertIn('test "$(dotnet --version)" = "10.0.103"', job)
        for step in (
            "Build and run affected authority tests",
            "Build and run workspace rule question tests",
            "Run Career Calendar authority tests",
            "Revalidate locked owner feed after early test graphs",
        ):
            self.assertIn(step, source)
            self.assertNotIn(step, consumer)
        self.assertNotIn("verify-no-siblings-package-plane.sh", source)
        self.assertEqual(1, consumer.count("verify-no-siblings-package-plane.sh"))
        self.assertIn("    needs: no-siblings\n", publisher)
        self.assertNotIn("if: always()", publisher)

    def test_required_consumer_check_rejects_failed_cancelled_or_skipped_source(self) -> None:
        _, consumer, _ = self.workflow_jobs()
        self.assertIn("    needs: source-regressions\n", consumer)
        self.assertIn("    if: always()\n", consumer)
        self.assertIn(
            "SOURCE_REGRESSION_RESULT: ${{ needs.source-regressions.result }}",
            consumer,
        )
        admission, remaining = consumer.split(
            "      - name: Require successful source regressions\n", 1
        )[1].split("      - name:", 1)
        self.assertNotIn("      - name:", consumer.split(
            "      - name: Require successful source regressions\n", 1
        )[0])
        script = textwrap.dedent(admission.split("        run: |\n", 1)[1])
        self.assertIn("Verify immutable no-siblings package plane and export bundle", remaining)
        for state in ("success", "failure", "cancelled", "skipped", "", "unknown"):
            with self.subTest(state=state):
                result = subprocess.run(
                    ["bash", "--noprofile", "--norc", "-c", script],
                    env={"PATH": os.defpath, "SOURCE_REGRESSION_RESULT": state},
                    text=True,
                    capture_output=True,
                    timeout=5,
                    check=False,
                )
                self.assertEqual(state == "success", result.returncode == 0)
        self.assertNotIn("if: always()", remaining)

    def test_default_caller_bootstraps_and_offline_caller_never_bootstraps(self) -> None:
        # Execute the real entry point with source-only stubs. Owner validation
        # deliberately terminates before any restore/build/package operation.
        verifier = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text()
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            scripts = root / "scripts/ai"
            scripts.mkdir(parents=True)
            (scripts / "verify.sh").write_text(verifier)
            (scripts / "_env.sh").write_text('repo_root="' + str(root) + '"\n')
            (scripts / "runtime-package-plane.py").write_text("pass\n")
            (scripts / "bootstrap-owner-contracts-feed.py").write_text(
                "import sys\nif '--print-version' in sys.argv: print('fixture')\nelse: sys.exit(31)\n"
            )
            marker = root / "bootstrap-called"
            lock_environment_check = (
                'test "$NuGetLockFilePath" = obj/package-plane.packages.lock.json || exit 32\n'
                'test "$RestorePackagesWithLockFile" = true || exit 33\n'
            )
            (scripts / "bootstrap-contracts-feed.sh").write_text(
                lock_environment_check + 'touch "' + str(marker) + '"\n'
            )
            sdk = root / "sdk"
            sdk.write_text("#!/bin/sh\n" + lock_environment_check + "echo 10.0.103\n")
            sdk.chmod(0o700)
            base = {"PATH": os.defpath, "CHUMMER_PACKAGE_PLANE_DOTNET": str(sdk),
                    "NuGetLockFilePath": "packages.lock.json", "RestorePackagesWithLockFile": "false"}
            for mode in (None, "offline"):
                env = dict(base)
                if mode:
                    env.update(CHUMMER_PACKAGE_PLANE_SOURCE_MODE=mode,
                               CHUMMER_PACKAGE_PLANE_OWNER_FEED=str(root),
                               CHUMMER_PACKAGE_PLANE_OFFLINE_SOURCE=str(root))
                result = subprocess.run(["bash", str(scripts / "verify.sh")], env=env,
                                        capture_output=True, text=True, timeout=5, check=False)
                self.assertEqual(31, result.returncode, result.stderr)
                self.assertEqual(mode is None, marker.exists())
                marker.unlink(missing_ok=True)
            for changes in ({"CHUMMER_PACKAGE_PLANE_OWNER_FEED": str(root)},
                            {"CHUMMER_PACKAGE_PLANE_SOURCE_MODE": "foreign"}):
                result = subprocess.run(["bash", str(scripts / "verify.sh")], env=base | changes,
                                        capture_output=True, text=True, timeout=5, check=False)
                self.assertNotEqual(0, result.returncode)
                self.assertFalse(marker.exists())

    def test_pack_row_authority_failure_stops_before_packing_or_continuation(self) -> None:
        verifier = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text()
        block = verifier.split("# Pack every non-leaf runtime project separately.", 1)[1].split(
            'dotnet restore "$consumer_root/Chummer.GmCharacterEdits/', 1
        )[0]
        script = """set -euo pipefail
runtime_properties=()
python3() { cat "$fixture_rows"; return "$fixture_status"; }
dotnet() { printf '%s\\n' "$2" >>"$marker"; }
""" + "# Pack every non-leaf runtime project separately." + block + """
printf 'continued\\n' >>"$marker"
"""
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            rows = root / "fixture-rows.tsv"
            rows.write_text("".join(f"{s.package_id}\t{s.project}\n" for s in runtime.PACKAGE_SPECS))
            marker = root / "pack-calls"
            env = {"PATH": os.defpath, "temporary_root": directory, "repo_root": directory,
                   "consumer_root": directory, "runtime_plane_script": "unused",
                   "runtime_lock_path": "unused", "isolated_feed": directory,
                   "candidate_id": "Chummer.Engine.Contracts",
                   "candidate_runtime_id": "Chummer.Engine.GmCharacterEdits",
                   "candidate_version": runtime.PACKAGE_VERSION,
                   "runtime_source_commit": runtime.SOURCE_COMMIT,
                   "candidate_repository": runtime.SOURCE_REPOSITORY,
                   "fixture_rows": str(rows), "marker": str(marker)}
            for status in (0, 37):
                with self.subTest(producer_status=status):
                    result = subprocess.run(
                        ["bash", "--noprofile", "--norc", "-c", script],
                        env=env | {"fixture_status": str(status)}, text=True,
                        capture_output=True, timeout=5, check=False,
                    )
                    self.assertEqual(status, result.returncode, result.stderr)
                    if status:
                        # Even emitted rows must not be consumed when validation fails.
                        self.assertFalse(marker.exists())
                    else:
                        expected = [str(root / s.project) for s in runtime.PACKAGE_SPECS
                                    if s.package_id not in (env["candidate_id"], env["candidate_runtime_id"])]
                        self.assertEqual(expected + ["continued"], marker.read_text().splitlines())
                        marker.unlink()

    def test_offline_lane_refuses_missing_or_network_inputs_before_sdk(self) -> None:
        verifier = REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh"
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            sdk = root / "sdk"
            called = root / "called"
            sdk.write_text("#!/bin/sh\necho called > '" + str(called) + "'\nexit 99\n")
            sdk.chmod(0o700)
            env = {"PATH": os.defpath, "TMPDIR": str(root),
                   "DOTNET_CLI_HOME": str(root / "cli"), "NUGET_PACKAGES": str(root / "packages"),
                   "CHUMMER_PACKAGE_PLANE_DOTNET": str(sdk),
                   "CHUMMER_PACKAGE_PLANE_SOURCE_MODE": "offline"}
            for owner, source in ((None, None), (str(root), "https://api.nuget.org/v3/index.json"),
                                  ("relative-owner-feed", str(root))):
                current = dict(env)
                if owner is not None:
                    current["CHUMMER_PACKAGE_PLANE_OWNER_FEED"] = owner
                if source is not None:
                    current["CHUMMER_PACKAGE_PLANE_OFFLINE_SOURCE"] = source
                with self.subTest(owner=owner, source=source):
                    result = subprocess.run(["bash", str(verifier)], env=current, text=True,
                                            capture_output=True, timeout=5, check=False)
                    self.assertNotEqual(0, result.returncode)
                    self.assertFalse(called.exists(), result.stderr)

    def test_offline_lane_refuses_a_different_sdk_before_restore(self) -> None:
        verifier = REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh"
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            sdk = root / "sdk"
            called = root / "called"
            sdk.write_text("#!/bin/sh\nprintf '%s\\n' \"$*\" >> '" + str(called) + "'\necho 10.0.104\n")
            sdk.chmod(0o700)
            env = {"PATH": os.defpath, "TMPDIR": str(root),
                   "DOTNET_CLI_HOME": str(root / "cli"), "NUGET_PACKAGES": str(root / "packages"),
                   "CHUMMER_PACKAGE_PLANE_OWNER_FEED": str(root),
                   "CHUMMER_PACKAGE_PLANE_OFFLINE_SOURCE": str(root),
                   "CHUMMER_PACKAGE_PLANE_DOTNET": str(sdk),
                   "CHUMMER_PACKAGE_PLANE_SOURCE_MODE": "offline"}
            result = subprocess.run(["bash", str(verifier)], env=env, text=True,
                                    capture_output=True, timeout=5, check=False)
            self.assertNotEqual(0, result.returncode)
            self.assertIn("requires exact SDK 10.0.103", result.stderr)
            self.assertEqual(["--version"], called.read_text().splitlines())

    def test_offline_source_mapping_keeps_owner_packages_out_of_general_cache(self) -> None:
        verifier = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text()
        config_function = verifier.split("write_package_nuget_config() {", 1)[1].split("\n}\n", 1)[0]
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            config = root / "NuGet.Config"
            owner = root / "owner & packages"
            source = root / "offline & archives"
            script = "write_package_nuget_config() {" + config_function + "\n}\n"
            script += 'source_mode=offline; offline_source="$3"; write_package_nuget_config "$1" "$2"\n'
            subprocess.run(["bash", "-c", script, "config-test", str(config), str(owner), str(source)],
                           env={"PATH": os.defpath}, capture_output=True, text=True, timeout=5, check=True)
            parsed = ET.parse(config).getroot()
            self.assertEqual(["clear", "add", "add"], [element.tag for element in parsed.find("packageSources")])
            self.assertEqual({"locked-owner-contracts": str(owner), "offline-packages": str(source)},
                             {element.attrib["key"]: element.attrib["value"] for element in parsed.findall("packageSources/add")})
            self.assertEqual({"locked-owner-contracts": ["Chummer.*"], "offline-packages": ["*"]},
                             {element.attrib["key"]: [child.attrib["pattern"] for child in element]
                              for element in parsed.findall("packageSourceMapping/packageSource")})
        self.assertIn('if [[ "$source_mode" == declared-source ]]; then\n  bash "$script_dir/bootstrap-contracts-feed.sh"\nfi', verifier)
        self.assertIn('"-p:RestoreConfigFile=$nuget_config"', verifier)
        self.assertIn("-p:RestoreAdditionalProjectSources=", verifier)
        self.assertIn("-p:RestoreFallbackFolders=", verifier)
        self.assertIn("-p:DisableImplicitNuGetFallbackFolder=true", verifier)

    def test_all_candidate_packs_bind_assembly_metadata_to_semantic_source(self) -> None:
        verifier = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(encoding="utf-8")
        packs = re.findall(r"(?m)^\s*dotnet pack .*?(?=\n\s*\n)", verifier, re.DOTALL)
        self.assertEqual(3, len(packs))
        for pack in packs:
            with self.subTest(pack=pack.splitlines()[0]):
                self.assertIn('-p:SourceRevisionId="$runtime_source_commit"', pack)
                self.assertIn('-p:RepositoryCommit="$runtime_source_commit"', pack)
                self.assertNotIn('-p:SourceRevisionId="$candidate_recipe_commit"', pack)

    def test_package_consumer_executes_all_eight_assembly_metadata_checks(self) -> None:
        verifier = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(encoding="utf-8")
        probe = verifier.split('cat >"$runtime_consumer_root/BoundaryProbe.cs" <<\'EOF\'\n', 1)[1].split('\nEOF', 1)[0]
        for package in runtime.load_lock(REPO_ROOT / "eng/runtime-package-plane.lock.json")["packages"]:
            self.assertIn('"' + package["id"] + '"', probe)
        self.assertIn('GetCustomAttribute<AssemblyInformationalVersionAttribute>()', probe)
        self.assertIn('StringComparison.Ordinal', probe)
        self.assertIn('dotnet "$runtime_consumer_root/bin/Release/net10.0/GmRuntimeConsumer.dll"', verifier)
        self.assertIn('"$candidate_version" "$runtime_source_commit"', verifier)
        self.assertIn('assembly metadata accepted a foreign semantic source', verifier)

    def test_bootstrap_freshness_runs_in_the_affected_authority_filter(self) -> None:
        workflow = (REPO_ROOT / ".github/workflows/package-plane.yml").read_text(encoding="utf-8")
        affected_step = workflow.split("- name: Build and run affected authority tests", 1)[1]
        affected_step = affected_step.split("- name:", 1)[0]
        self.assertIn("dotnet test Chummer.Tests/Chummer.Tests.csproj", affected_step)
        self.assertIn("FullyQualifiedName~CharacterCreationBootstrapServiceTests", affected_step)
        self.assertIn("FullyQualifiedName~CharacterCreationPrerequisiteDigestTests", affected_step)
        self.assertIn("FullyQualifiedName~CharacterCreationFinalizationServiceTests", affected_step)
        self.assertIn("FullyQualifiedName~WorkspaceCharacterAfterRunRewardTests", affected_step)
        self.assertIn("FullyQualifiedName~CharacterAfterRunSettlementRulesTests", affected_step)

    def test_late_receipt_uses_the_same_locked_authority_as_packing(self) -> None:
        verifier = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(encoding="utf-8")
        self.assertIn(f'candidate_version="{runtime.PACKAGE_VERSION}"', verifier)
        self.assertIn(f'runtime_source_commit="{runtime.SOURCE_COMMIT}"', verifier)
        self.assertEqual(1, verifier.count(runtime.PACKAGE_VERSION))
        self.assertEqual(1, verifier.count(runtime.SOURCE_COMMIT))
        self.assertIn('  "$receipt_path" \\\n  "$candidate_version" \\\n  "$runtime_source_commit" "$source_mode" <<\'PY\'', verifier)

    def test_workflow_upload_is_pinned_and_fail_closed(self) -> None:
        workflow = (REPO_ROOT / ".github/workflows/package-plane.yml").read_text(encoding="utf-8")
        self.assertIn(
            "actions/upload-artifact@ea165f8d65b6e75b540449e92b4886f43607fa02",
            workflow,
        )
        self.assertNotIn("uses: actions/upload-artifact@v", workflow)
        self.assertIn("CHUMMER_RUNTIME_PACKAGE_EXPORT_DIR: ${{ runner.temp }}/", workflow)
        self.assertIn("if-no-files-found: error", workflow)
        self.assertIn("retention-days: 5", workflow)

    def test_sdk_archive_install_is_exact_and_installer_free(self) -> None:
        workflow = (REPO_ROOT / ".github/workflows/package-plane.yml").read_text(encoding="utf-8")
        self.assertIn(runtime.SDK_ARCHIVE_URL, workflow)
        self.assertIn(runtime.SDK_ARCHIVE_SHA512, workflow)
        self.assertIn("dotnet-sdk-10.0.103-linux-x64.tar.gz", workflow)
        self.assertIn("sha512sum --check --strict", workflow)
        self.assertIn("--extract-sdk-archive", workflow)
        self.assertNotIn("dotnet-install.sh", workflow)
        self.assertNotIn("core_dotnet_script", workflow)
        self.assertNotIn('mkdir --mode=0755 "${core_dotnet_root}"', workflow)
        validator = SCRIPT_PATH.read_text(encoding="utf-8")
        self.assertEqual(runtime.SDK_RID, "linux-x64")
        self.assertIn('Path(f"/proc/self/fd/{destination_descriptor}")', validator)
        self.assertIn("tempfile.TemporaryFile", validator)
        download = workflow.index(runtime.SDK_ARCHIVE_URL)
        digest = workflow.index("sha512sum --check --strict")
        extract = workflow.index("--extract-sdk-archive")
        executable = workflow.index('test -x "${core_dotnet_root}/dotnet"')
        self.assertLess(download, digest)
        self.assertLess(digest, extract)
        self.assertLess(extract, executable)

    def test_early_restores_use_only_the_locked_source_mapping_and_cache(self) -> None:
        workflow = (REPO_ROOT / ".github/workflows/package-plane.yml").read_text(
            encoding="utf-8"
        )
        self.assertIn(
            'core_nuget_config="${RUNNER_TEMP}/chummer-core-package-plane.NuGet.Config"',
            workflow,
        )
        self.assertIn(
            'core_nuget_packages="${RUNNER_TEMP}/chummer-core-package-plane-packages"',
            workflow,
        )
        self.assertIn("<clear />", workflow)
        self.assertIn('<package pattern="Chummer.*" />', workflow)
        self.assertIn('<package pattern="*" />', workflow)
        self.assertIn('echo "NUGET_PACKAGES=${core_nuget_packages}"', workflow)
        self.assertEqual(workflow.count('--configfile "${CHUMMER_CI_NUGET_CONFIG}"'), 2)
        self.assertEqual(workflow.count('--packages "${CHUMMER_CI_NUGET_PACKAGES}"'), 2)
        self.assertGreaterEqual(workflow.count("-p:RestoreAdditionalProjectSources="), 2)
        self.assertGreaterEqual(workflow.count("-p:RestoreFallbackFolders="), 2)
        self.assertGreaterEqual(workflow.count("-p:DisableImplicitNuGetFallbackFolder=true"), 2)
        self.assertEqual(workflow.count("--force"), 2)
        self.assertGreaterEqual(workflow.count("--no-cache"), 2)
        self.assertEqual(workflow.count("ambient package folder in"), 2)
        self.assertEqual(workflow.count("owner package identities drifted in"), 2)
        self.assertEqual(workflow.count("owner package source drifted in"), 2)
        self.assertEqual(workflow.count('/ ".nupkg.metadata"'), 2)
        restore_tests = workflow.index("Restore affected Core test graph from exact sources")
        restore_feature = workflow.index(
            "Restore deterministic feature-slice graph from exact sources"
        )
        revalidate = workflow.index("Revalidate locked owner feed after early test graphs")
        export = workflow.index("Verify immutable no-siblings package plane and export bundle")
        self.assertLess(restore_tests, restore_feature)
        self.assertLess(restore_feature, revalidate)
        self.assertLess(revalidate, export)

    def test_verifier_revalidates_before_receipt_and_export(self) -> None:
        verifier = (REPO_ROOT / "scripts/ai/verify-no-siblings-package-plane.sh").read_text(
            encoding="utf-8"
        )
        final_validate = verifier.rfind("--validate-feed")
        receipt = verifier.rfind('"$runtime_source_commit" "$source_mode" <<\'PY\'')
        export = verifier.rfind("--export-bundle")
        self.assertGreater(final_validate, 0)
        self.assertGreater(receipt, final_validate)
        self.assertGreater(export, receipt)


class RuntimeRecipeCheckoutTests(unittest.TestCase):
    """Exercise real Git blobs, filters and parent trees without a package build."""

    def setUp(self) -> None:
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.repo = Path(temporary.name)
        self.git("init", "--quiet")
        self.git("config", "user.name", "Recipe checkout test")
        self.git("config", "user.email", "recipe-test@example.invalid")
        self.git("config", "core.autocrlf", "false")
        self.legacy = "Classic Forms/Legacy.resx"
        self.original = b"<root>\r\n  <value>reviewed</value>\r\n</root>\r\n"
        files = {
            ".gitattributes": b"*.resx text eol=crlf\n*.props text eol=crlf\n*.cs text eol=crlf\n",
            self.legacy: self.original,
            "Directory.Build.props": b"<Project>\r\n</Project>\r\n",
            "runtime.cs": b"// reviewed runtime\n",
            **{p: b"source\n" for p in runtime.ALLOWED_RECIPE_DELTA},
        }
        for member, content in files.items():
            self.write(member, content)
            self.stage_raw(member)
        self.source = self.commit()
        source_patch = mock.patch.object(runtime, "SOURCE_COMMIT", self.source)
        source_patch.start()
        self.addCleanup(source_patch.stop)
        for member in runtime.ALLOWED_RECIPE_DELTA:
            self.write(member, b"recipe\n")
            self.stage_raw(member)
        self.recipe = self.commit(self.source)
        # A normal LF blob checked out with CRLF is still governed by Git's
        # existing conversion rules; the new exception is raw-blob equality.
        self.write("runtime.cs", b"// reviewed runtime\r\n")

    def git(self, *args: str, data: bytes | None = None) -> str:
        result = subprocess.run(("git", *args), cwd=self.repo, input=data,
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=True)
        return result.stdout.decode().strip()

    def write(self, member: str, content: bytes) -> None:
        path = self.repo / member
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(content)

    def stage_raw(self, member: str) -> None:
        # Deliberately preserve the legacy CRLF blob instead of normalizing it
        # through git add. This is the actual CI failure's repository condition.
        blob = self.git("hash-object", "-w", "--stdin", data=(self.repo / member).read_bytes())
        self.git("update-index", "--add", "--cacheinfo", "100644", blob, member)

    def commit(self, *parents: str) -> str:
        args = ["commit-tree", self.git("write-tree")]
        for parent in parents:
            args.extend(("-p", parent))
        commit = self.git(*args, data=b"recipe checkout fixture\n")
        self.git("update-ref", "HEAD", commit)
        return commit

    def test_legacy_crlf_blobs_pass_without_normalizing_bytes(self) -> None:
        self.assertIn(self.legacy, self.git("diff", "--name-only", self.source).splitlines())
        self.assertTrue(runtime._matches_source_blob(self.repo, self.legacy))
        self.assertEqual(set(runtime.ALLOWED_RECIPE_DELTA), runtime._recipe_changes(self.repo))
        self.assertEqual(self.original, (self.repo / self.legacy).read_bytes())

    def test_synthetic_merge_preserves_both_real_parents_and_recipe_delta(self) -> None:
        merge = self.commit(self.source, self.recipe)
        self.assertEqual(f"{self.source} {self.recipe}", self.git("show", "-s", "--format=%P", merge))
        self.assertEqual(set(runtime.ALLOWED_RECIPE_DELTA), runtime._recipe_changes(self.repo))

    def test_legacy_resource_content_edit_is_not_ignored(self) -> None:
        self.write(self.legacy, self.original.replace(b"reviewed", b"changed"))
        self.assertIn(self.legacy, runtime._recipe_changes(self.repo))

    def test_build_property_edit_is_not_ignored(self) -> None:
        self.write("Directory.Build.props", b"<Project>changed</Project>\r\n")
        self.assertIn("Directory.Build.props", runtime._recipe_changes(self.repo))

    def test_line_ending_only_drift_is_not_a_raw_blob_match(self) -> None:
        self.write(self.legacy, self.original.replace(b"\r\n", b"\n"))
        self.assertFalse(runtime._matches_source_blob(self.repo, self.legacy))
        self.assertIn(self.legacy, runtime._recipe_changes(self.repo))

    def test_executable_mode_drift_is_not_ignored(self) -> None:
        (self.repo / self.legacy).chmod(0o755)
        self.assertFalse(runtime._matches_source_blob(self.repo, self.legacy))
        self.assertIn(self.legacy, runtime._recipe_changes(self.repo))

    def test_symlink_to_exact_bytes_is_not_ignored(self) -> None:
        self.write("target", self.original)
        (self.repo / self.legacy).unlink()
        (self.repo / self.legacy).symlink_to(self.repo / "target")
        self.assertFalse(runtime._matches_source_blob(self.repo, self.legacy))
        self.assertIn(self.legacy, runtime._recipe_changes(self.repo))

    def test_missing_legacy_resource_is_not_ignored(self) -> None:
        (self.repo / self.legacy).unlink()
        self.assertIn(self.legacy, runtime._recipe_changes(self.repo))

    def test_filename_cannot_select_another_source_blob_as_a_pathspec(self) -> None:
        member = ":(top)Directory.Build.props"
        self.write(member, b"original literal filename\n")
        self.stage_raw(member)
        source = self.commit(self.recipe)
        self.write(member, (self.repo / "Directory.Build.props").read_bytes())
        with mock.patch.object(runtime, "SOURCE_COMMIT", source):
            self.assertFalse(runtime._matches_source_blob(self.repo, member))
            self.assertIn(member, runtime._recipe_changes(self.repo))

    def test_committed_runtime_edit_cannot_hide_behind_restored_worktree(self) -> None:
        self.write("runtime.cs", b"// unreviewed runtime\n")
        self.stage_raw("runtime.cs")
        self.commit(self.recipe)
        self.write("runtime.cs", b"// reviewed runtime\n")
        self.assertTrue(runtime._matches_source_blob(self.repo, "runtime.cs"))
        self.assertIn("runtime.cs", runtime._recipe_changes(self.repo))

    def test_committed_attribute_edit_cannot_hide_behind_restored_worktree(self) -> None:
        original = (self.repo / ".gitattributes").read_bytes()
        self.write(".gitattributes", b"* -text\n")
        self.stage_raw(".gitattributes")
        self.commit(self.recipe)
        self.write(".gitattributes", original)
        self.assertIn(".gitattributes", runtime._recipe_changes(self.repo))

    def test_missing_live_recipe_member_is_not_supplied_by_head(self) -> None:
        member = runtime.ALLOWED_RECIPE_DELTA[0]
        self.write(member, b"source\n")
        self.assertNotIn(member, runtime._recipe_changes(self.repo))


if __name__ == "__main__":
    unittest.main()
