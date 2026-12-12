from __future__ import annotations

import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest import mock


ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location("runtime_source_preseal", ROOT / "scripts/ai/runtime-source-preseal.py")
preseal = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(preseal)


class RuntimeSourcePresealTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        for path in (preseal.TOOL_PATH, "eng/runtime-package-plane.lock.json",
                     "scripts/ai/verify-no-siblings-package-plane.sh"):
            target = self.root / path
            target.parent.mkdir(parents=True, exist_ok=True)
            # Keep source-stage fixtures valid after the successor recipe moves.
            fixture_commit = ("65c2ee2de6f05b440cce2efaa218dbca59a479d1"
                              if path.startswith("eng/") else preseal.VERIFIED_MAIN)
            target.write_bytes(preseal.git(ROOT, "show", f"{fixture_commit}:{path}"))

    def source_git(self, root, *args):
        if args[:2] == ("diff", "--name-only"):
            return b"Chummer.Application/Characters/ChangedProduct.cs\n"
        return b""

    def test_exact_checkout_has_an_explicit_stage(self):
        # A future recipe still has to pass full repository validation here.
        self.assertIn(preseal.stage(ROOT), ("product-source", "recipe"))

    def test_product_source_does_not_invoke_package_qualification(self):
        module = preseal.current_tool(self.root)
        with mock.patch.object(preseal, "git", side_effect=self.source_git), \
                mock.patch.object(preseal, "current_tool", return_value=module), \
                mock.patch.object(module, "validate_repository", side_effect=AssertionError("package qualification")):
            self.assertEqual("product-source", preseal.stage(self.root))

    def test_source_stage_rejects_modified_lock_tool_or_package_verifier(self):
        for path in (preseal.TOOL_PATH, "eng/runtime-package-plane.lock.json",
                     "scripts/ai/verify-no-siblings-package-plane.sh"):
            with self.subTest(path=path):
                target = self.root / path
                original = target.read_bytes()
                target.write_bytes(original + b"\n")
                try:
                    with mock.patch.object(preseal, "git", side_effect=self.source_git):
                        with self.assertRaisesRegex(ValueError, "digest differs"):
                            preseal.stage(self.root)
                finally:
                    target.write_bytes(original)

    def test_source_stage_requires_product_changes(self):
        with mock.patch.object(preseal, "git", return_value=b""):
            with self.assertRaisesRegex(ValueError, "changed product tree"):
                preseal.stage(self.root)

    def test_successor_recipe_cannot_fall_back_after_repository_failure(self):
        lock_path = self.root / "eng/runtime-package-plane.lock.json"
        lock = json.loads(lock_path.read_text())
        lock["runtime_source"]["commit"] = "1" * 40
        lock_path.write_text(json.dumps(lock))
        module = mock.Mock()
        module.load_lock.return_value = lock
        module.validate_repository.side_effect = ValueError("bad recipe")
        with mock.patch.object(preseal, "current_tool", return_value=module):
            with self.assertRaisesRegex(ValueError, "bad recipe"):
                preseal.stage(self.root)
            module.validate_repository.assert_called_once_with(self.root, lock)
            module.validate_repository.side_effect = None
            self.assertEqual("recipe", preseal.stage(self.root))

    def test_recipe_only_delta_still_requires_full_repository_validation(self):
        module = preseal.current_tool(self.root)
        delta = "\n".join(module.ALLOWED_RECIPE_DELTA).encode()
        with mock.patch.object(preseal, "git", return_value=delta), \
                mock.patch.object(preseal, "current_tool", return_value=module), \
                mock.patch.object(module, "validate_repository", side_effect=ValueError("authority drift")) as validate:
            with self.assertRaisesRegex(ValueError, "authority drift"):
                preseal.stage(self.root)
            validate.assert_called_once()

    def test_sdk_tool_is_exact_verified_main_blob_and_ancestor(self):
        module = preseal.pinned_sdk_tool(ROOT)
        self.assertEqual("10.0.103", module.SDK_VERSION)
        self.assertEqual(preseal.UNSEALED_SOURCE, module.SOURCE_COMMIT)
        original = preseal.git(ROOT, "show", f"{preseal.VERIFIED_MAIN}:{preseal.TOOL_PATH}")
        with mock.patch.object(preseal, "git", side_effect=[b"", original + b"\n"]):
            with self.assertRaisesRegex(ValueError, "SDK extraction tool digest differs"):
                preseal.pinned_sdk_tool(ROOT)
        with mock.patch.object(preseal, "git", side_effect=ValueError("not an ancestor")):
            with self.assertRaisesRegex(ValueError, "not an ancestor"):
                preseal.pinned_sdk_tool(ROOT)

    def test_sdk_extraction_only_calls_bound_archive_extractor(self):
        module = preseal.pinned_sdk_tool(ROOT)
        archive, destination = self.root / "sdk.tar.gz", self.root / "sdk"
        argv = ["runtime-source-preseal.py", "--extract-sdk-archive", "--archive", str(archive),
                "--destination", str(destination)]
        with mock.patch.object(sys, "argv", argv), \
                mock.patch("builtins.print"), \
                mock.patch.object(preseal, "pinned_sdk_tool", return_value=module), \
                mock.patch.object(module, "validate_repository", side_effect=AssertionError("repository qualification")), \
                mock.patch.object(module, "_extract_digest_bound_tar_gz") as extract:
            preseal.main()
            extract.assert_called_once_with(archive, destination, module.SDK_ARCHIVE_SHA512)

    def test_affected_filter_includes_actual_integration_fixtures(self):
        names = preseal.affected_test_classes(ROOT)
        for name in ("CharacterDroneTargetingTests", "FileWorkspaceStoreAppliedAmend9976Tests",
                     "SessionPlayOperationRuntimeTests", "InitialEdgeTests", "Sr6CreationFinalizationTests"):
            self.assertIn(name, names)
        self.assertEqual(len(names), len(set(names)))
        with mock.patch.object(preseal, "git", return_value=b""):
            with self.assertRaisesRegex(ValueError, "no changed"):
                preseal.affected_test_classes(ROOT)

    def test_shared_amend_fixture_reader_selects_its_regressions(self):
        with mock.patch.object(preseal, "git", return_value=b"Chummer.Tests/AppliedAmendFixtureData.cs\n"):
            self.assertEqual(preseal.affected_test_classes(ROOT), ["AppliedAmendFixtureDataTests"])
        with mock.patch.object(preseal, "git", return_value=b"Chummer.Tests/UnknownFixtureHelper.cs\n"):
            with self.assertRaisesRegex(ValueError, "explicit fixture"):
                preseal.affected_test_classes(ROOT)

    def test_real_source_sdk_command_rejects_bad_bytes_without_recipe_gate(self):
        archive, destination = self.root / "sdk.tar.gz", self.root / "sdk"
        archive.write_bytes(b"not the pinned SDK")
        result = subprocess.run(
            [sys.executable, str(ROOT / "scripts/ai/runtime-source-preseal.py"),
             "--repo-root", str(ROOT), "--extract-sdk-archive", "--archive", str(archive),
             "--destination", str(destination)], capture_output=True, text=True, timeout=10,
        )
        self.assertNotEqual(0, result.returncode)
        self.assertIn("SDK archive SHA-512 differs from authority", result.stderr)
        self.assertNotIn("package recipe delta differs", result.stderr)
        self.assertFalse(destination.exists())

    def test_trx_requires_each_changed_fixture_to_execute_and_pass(self):
        xml = '''<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <TestDefinitions><UnitTest id="1"><TestMethod className="Chummer.Tests.ChangedTests" /></UnitTest></TestDefinitions>
          <Results><UnitTestResult testId="1" executionId="run1" outcome="Passed" /></Results>
          <ResultSummary outcome="Completed"><Counters total="1" executed="1" passed="1" failed="0" /></ResultSummary>
        </TestRun>'''
        path = self.root / "tests.trx"
        path.write_text(xml)
        preseal.verify_affected_trx(path, ["ChangedTests"])
        with self.assertRaisesRegex(ValueError, "did not execute"):
            preseal.verify_affected_trx(path, ["OmittedTests"])
        for bad in (xml.replace('outcome="Passed"', 'outcome="NotExecuted"'),
                    xml.replace('executed="1"', 'executed="0"'),
                    xml.replace('testId="1"', 'testId="missing"'),
                    xml.replace('</Results>', '<UnitTestResult testId="1" executionId="run1" outcome="Passed" /></Results>')):
            with self.subTest(xml=bad):
                path.write_text(bad)
                with self.assertRaises(ValueError):
                    preseal.verify_affected_trx(path, ["ChangedTests"])

    def test_workflow_gates_every_package_step_and_publisher_on_recipe(self):
        workflow = (ROOT / ".github/workflows/package-plane.yml").read_text()
        source, tail = workflow.split("  prepare-source-regressions:\n", 1)[1].split("  no-siblings:\n", 1)
        consumer, publisher = tail.split("  publish-public-runtime-package-handoff:\n", 1)
        for step in ("Install the digest-locked .NET SDK archive",
                     "Assert the package plane uses exact SDK 10.0.103",
                     "Verify full sealed-recipe authority tests",
                     "Verify immutable no-siblings package plane and export bundle",
                     "Upload exact Core runtime package bundle",
                     "Verify uploaded runtime package artifact authority"):
            self.assertIn(f"      - name: {step}\n        if: steps.runtime-stage.outputs.stage == 'recipe' && env.DEFER_REGRESSIONS != 'true'\n", consumer)
        self.assertIn("needs.no-siblings.outputs.runtime-stage == 'recipe' &&", publisher)
        self.assertIn('test "${core_stage}" = "${SOURCE_RUNTIME_STAGE}"', consumer)
        self.assertIn("SOURCE_REGRESSION_RESULT", consumer)
        self.assertIn("runtime-source-preseal.py", source)
        self.assertNotIn("python3 scripts/ai/runtime-package-plane.py", source)
        self.assertIn("run-source-regressions.py", source)
        self.assertIn("--assembly Chummer.Tests/bin/Release/net10.0/Chummer.Tests.dll", source)
        self.assertIn("tests/test_package_plane.py", source)


if __name__ == "__main__":
    unittest.main()
