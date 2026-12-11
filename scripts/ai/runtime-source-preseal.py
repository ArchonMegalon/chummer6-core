#!/usr/bin/env python3
"""Admit the product-source half of the source/recipe split, never a package.

The historical recipe remains frozen during source integration. A successor
recipe must advance its source identity and pass the existing full validator.
Only SDK extraction may reuse the independently pinned main tool.
"""

from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
from pathlib import Path
import re
import subprocess
import sys
import types
import xml.etree.ElementTree as ET


VERIFIED_MAIN = "4833329698172449d6f51d89a61198502ee4dc43"
UNSEALED_SOURCE = "1535d80aae4e64a4d01f4d2e0765295a6293aac5"
TOOL_PATH = "scripts/ai/runtime-package-plane.py"
TOOL_SHA256 = "dbeddc43e2811851196e51569899eaf6e3ab8071584919b53b2b2477adcfbbde"
# Exact public PR 185 input. This stale recipe is NOT authority for new bytes.
UNSEALED_LOCK_SHA256 = "340eabb688042e5d315a9e19814a521a04d24ba1d1a427b08824c54e438cfab1"
VERIFIER_SHA256 = "5bb8f1f7cb966fa6a18c5ccba20696413add1b8923a3caaf9dbc8851f36eb3a3"


def git(root: Path, *args: str) -> bytes:
    return subprocess.check_output(["git", *args], cwd=root)


def require_digest(raw: bytes, expected: str, label: str) -> None:
    if hashlib.sha256(raw).hexdigest() != expected:
        raise ValueError(f"{label} digest differs from the source-stage authority")


def pinned_sdk_tool(root: Path):
    git(root, "merge-base", "--is-ancestor", VERIFIED_MAIN, "HEAD")
    raw = git(root, "show", f"{VERIFIED_MAIN}:{TOOL_PATH}")
    require_digest(raw, TOOL_SHA256, "verified-main SDK extraction tool")
    module = types.ModuleType("pinned_runtime_sdk_extractor")
    sys.modules[module.__name__] = module
    exec(compile(raw, f"{VERIFIED_MAIN}:{TOOL_PATH}", "exec"), module.__dict__)
    return module


def current_tool(root: Path):
    spec = importlib.util.spec_from_file_location("current_runtime_recipe", root / TOOL_PATH)
    if spec is None or spec.loader is None:
        raise ValueError("runtime recipe tool is unavailable")
    module = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = module
    spec.loader.exec_module(module)
    return module


def stage(root: Path) -> str:
    lock_path = root / "eng/runtime-package-plane.lock.json"
    lock_bytes = lock_path.read_bytes()
    source = json.loads(lock_bytes)["runtime_source"]["commit"]
    if source != UNSEALED_SOURCE:
        # No failed recipe validation can fall back to source-only success.
        module = current_tool(root)
        module.validate_repository(root, module.load_lock(lock_path))
        return "recipe"

    require_digest((root / TOOL_PATH).read_bytes(), TOOL_SHA256, "unsealed recipe tool")
    module = current_tool(root)
    lock = module.load_lock(lock_path)
    changed = set(git(root, "diff", "--name-only", UNSEALED_SOURCE).decode().splitlines())
    if changed == set(module.ALLOWED_RECIPE_DELTA):
        module.validate_repository(root, lock)
        return "recipe"

    # This is an explicit frozen source-stage authority, not a general exception
    # for invalid recipes. Partial recipe updates fail here instead of publishing.
    require_digest(lock_bytes, UNSEALED_LOCK_SHA256, "unsealed recipe lock")
    require_digest((root / "scripts/ai/verify-no-siblings-package-plane.sh").read_bytes(),
                   VERIFIER_SHA256, "unsealed package verifier")
    git(root, "merge-base", "--is-ancestor", VERIFIED_MAIN, "HEAD")
    product = git(root, "diff", "--name-only", VERIFIED_MAIN, "HEAD", "--",
                  "Chummer.Application", "Chummer.Contracts", "Chummer.Infrastructure",
                  "Chummer.Rulesets.Hosting", "Chummer.Rulesets.Sr5", "Chummer.Rulesets.Sr6")
    if not product.strip():
        raise ValueError("source stage requires a changed product tree")
    return "product-source"


def affected_test_classes(root: Path) -> list[str]:
    # Partial test files select their complete fixture. Keep the existing source
    # regression filter as well; this adds the integration's changed fixtures.
    changed = git(root, "diff", "--name-only", "--diff-filter=AMR", VERIFIED_MAIN,
                  "HEAD", "--", "Chummer.Tests").decode().splitlines()
    # The fixture reader is shared with the native amend and Origin tests.
    # Its own regression class covers the default inputs and changed XML.
    helpers = {"Chummer.Tests/AppliedAmendFixtureData.cs": "AppliedAmendFixtureDataTests"}
    names = {helpers.get(path, Path(path).name.split(".")[0])
             for path in changed if path.endswith(".cs")}
    if any(not re.fullmatch(r"[A-Za-z_][A-Za-z_0-9]*Tests", name) for name in names):
        raise ValueError("changed test file needs an explicit fixture selection")
    if not names:
        raise ValueError("no changed source test fixtures were selected")
    return sorted(names)


def verify_affected_trx(path: Path, expected: list[str]) -> None:
    ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
    root = ET.parse(path).getroot()
    summary = root.find("t:ResultSummary", ns)
    if summary is None or summary.get("outcome") != "Completed":
        raise ValueError("affected source tests did not complete")
    definitions = {}
    for row in root.findall("t:TestDefinitions/t:UnitTest", ns):
        method = row.find("t:TestMethod", ns)
        identity = row.get("id")
        if not identity or identity in definitions or method is None:
            raise ValueError("missing or duplicate affected test definition")
        definitions[identity] = method.get("className", "").split(",")[0].rsplit(".", 1)[-1]
    observed = set()
    executions = set()
    results = root.findall("t:Results/t:UnitTestResult", ns)
    for row in results:
        execution = row.get("executionId")
        if (row.get("outcome") != "Passed" or not execution or execution in executions
                or row.get("testId") not in definitions):
            raise ValueError("failed, missing, or duplicate affected test result")
        executions.add(execution)
        observed.add(definitions[row.get("testId")])
    counters = summary.find("t:Counters", ns)
    required = {"total": len(results), "executed": len(results), "passed": len(results)}
    if not results or counters is None or not required.keys() <= counters.attrib.keys():
        raise ValueError("affected source TRX lacks executed tests")
    if any(int(value) != required.get(name, 0) for name, value in counters.attrib.items()):
        raise ValueError("affected source TRX counters do not match passing results")
    if not expected or set(expected) - observed:
        raise ValueError(f"changed source fixtures did not execute: {sorted(set(expected) - observed)}")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo-root", type=Path, default=Path.cwd())
    actions = parser.add_mutually_exclusive_group(required=True)
    actions.add_argument("--stage", action="store_true")
    actions.add_argument("--extract-sdk-archive", action="store_true")
    actions.add_argument("--affected-test-filter", action="store_true")
    actions.add_argument("--verify-affected-trx", type=Path)
    parser.add_argument("--archive", type=Path)
    parser.add_argument("--destination", type=Path)
    args = parser.parse_args()
    root = args.repo_root.resolve()
    if args.stage:
        print(stage(root))
    elif args.affected_test_filter:
        print("|".join("FullyQualifiedName~" + name for name in affected_test_classes(root)))
    elif args.verify_affected_trx:
        expected = affected_test_classes(root)
        verify_affected_trx(args.verify_affected_trx, expected)
        print(f"affected source fixtures: {len(expected)} executed and passed")
    else:
        if args.archive is None or args.destination is None:
            parser.error("SDK extraction requires --archive and --destination")
        module = pinned_sdk_tool(root)
        module._extract_digest_bound_tar_gz(args.archive.absolute(), args.destination.absolute(),
                                          module.SDK_ARCHIVE_SHA512)
        print(f"source-ci-sdk: {module.SDK_VERSION}; verified tool {VERIFIED_MAIN}")


if __name__ == "__main__":
    main()
