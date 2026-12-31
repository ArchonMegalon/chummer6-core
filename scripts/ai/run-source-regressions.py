#!/usr/bin/env python3
"""Discover, partition and attest affected Core rows on source runners.

No builds/restores, third-party Python packages, merged TRX, or retries. The job
builds once before this script. Hosted shards reuse that exact compiled graph
and discovery; the aggregate rechecks original VSTest TRX as the evidence.
"""
from __future__ import annotations

import argparse
from collections import Counter, defaultdict
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import shutil
import signal
import subprocess
import sys
import tarfile
import time
import xml.etree.ElementTree as ET

_platform_spec = importlib.util.spec_from_file_location(
    'source_regression_platforms', Path(__file__).with_name('source_regression_platforms.py'))
platforms = importlib.util.module_from_spec(_platform_spec)
_platform_spec.loader.exec_module(platforms)

SDK = "10.0.103"
MAX_WORKERS = 4
# Hosted runners have four CPUs. One VSTest host owns each runner so CPU-heavy
# policy methods retain the uncontended 45-minute session budget. Capacity comes
# from independent runners, never more contenders on the same runner.
# In run 52627249817 two 76-batch shards exhausted the total budget.
# Keep the original hosts and tests intact, with at most 56 batches per
# runner for that 1,224-batch plan.
HOSTED_SHARDS = 22
# Run 48365289309 completed 900 of 4083 Linux rows in 69 minutes.
# Allow one bounded run of the full selection plus method startup overhead.
BUDGET_SECONDS = 330 * 60
BATCH_SECONDS = 45 * 60
# Run 49992508444 exhausted a full session on this single committed-retry
# case. Keep its transaction in one test host and within the shard deadline.
SINGLE_CASE_SECONDS = {
    # Run 52432804744, shard 11, batch 48. This one MSTest row preserves
    # a real reviewed Apply, metadata save, retained archive, first Play
    # and Origin across cold stores. Keep the transaction together and
    # charge its placement explicitly within the unchanged shard deadline.
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "ReviewedAmmo4731_native_Troll_saved_metadata_edit_before_first_Play_preserves_historical_completion_and_Origin": 75 * 60,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "Initiative925_committed_v4_complete_retry_requires_genuine_complete_and_reconciles_before_refusal": 75 * 60,
}
# Run 48365289309: eight policy methods / 22 rows exceeded 2700s while
# sharing four CPUs with three other hosts. A row is not a unit of runtime.
# Isolate this fixture's methods, keeping every DataRow under its exact FQN.
# This fixes pack granularity, not total capacity; deadlines still fail closed.
# Completion history and source revalidation also exceeded the session
# budget when packed together (runs 49675662166 and 49692822770).
METHOD_ISOLATED_FIXTURES = frozenset({
    "Chummer.Tests.CharacterCreationEffectivePolicyTests",
    "Chummer.Tests.CharacterCreationCompletionApplyTests",
    # Recovery checkpoints reopen the real private store. Two methods alone
    # can consume the 45-minute session budget when grouped. Keep each
    # method's original rows together and distribute them across hosts.
    "Chummer.Tests.InitialEdgeTests",
    "Chummer.Tests.CharacterSr5NaturalRecoveryTransactionTests",
})
# These policy methods exceeded one VSTest session's time budget. Check each
# original data row in its own session, preserving its declared MSTest identity.
ROW_ISOLATED_METHODS = frozenset({
    # Run 52795036402, shard 21, batch 2 hit 2700s while all eight
    # independent equipment preview scenarios shared one VSTest host.
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "Play_equipment_lends_only_one_calculation_to_a_fresh_preview_read",
    # Run 52603552649, shard 8, batch 10 timed out after 2700s. Each
    # equipment scenario builds and persists its own completed runner.
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "Play_equipment_opening_revalidates_current_sources_and_ends_after_one_request",
    # Run 52505315381, shard 2, batch 17 exceeded 2700s for two
    # LeasedProjection faults. These independent policy transactions also
    # have little headroom on slower hosts (1600s+ observed or estimated).
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "LeasedProjection_canceled_previews_and_late_write_faults_cannot_publish_or_reuse_calculation",
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "LeasedProjection_late_retained_source_drift_refuses_result_and_next_operation_replays",
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "LocalCaptureStoreProjection_same_store_confirm_reuses_until_publication_and_reopens_independently",
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "MutableQueries4846_immutable_and_injected_parsers_commit_once_and_revalidate_archive",
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "CompletionReadback5035_post_rename_tamper_cannot_acknowledge_from_memory_or_replay",
    # Run 52490335219, shard 4, batch 3 timed out on ten independent
    # stores. Two other multi-row batches took 2345s and 2251s in
    # 52432804744. Keep each complete transaction within one host.
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "Initial_native_completion_refuses_changed_inputs_before_semantic_borrow",
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "LocalCaptureProjection_initial_Play_read_reuses_completion_replays_independently_and_refuses_source_tamper",
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "RiggerTransportDrone_native_resources_A_mundane_starter_equipment_completes_applies_and_reopens",
    # Run 52419556298 timed out with all seven archive faults in one
    # host. Each row prepares its own reviewed save and flush callback.
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "VerifiedArchive4807_verified_review_rechecks_changes_after_temp_flush_without_commit_or_replay",
    # Run 52071101843 grouped three full retained-store journeys into one
    # 45-minute session. Keep every original row and its exact VSTest name.
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "LeasedProjection_Reserve_late_fault_after_flush_cannot_publish_or_commit",
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "Wizard_cancellation_while_queued_does_not_publish",
    # These cases also prepare and persist a complete runner per row.
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "ConditionReadReuse_lends_bounded_history_only_within_one_read_and_rejects_exact_byte_drift",
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "ConditionReadReuse_claimed_write_lends_history_but_rechecks_sources_after_flush",
    # Each transfer fault needs its own real finalized runner, retained
    # damage history and staged write. Never share a failed transaction
    # with a subsequent fault or group their setup under one session.
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "ConditionTransferLoan_claim_keeps_both_fresh_final_evaluations_after_callbacks",
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "ConditionTransferLoan_returning_final_after_callback_cannot_publish_changed_authority",
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "ConditionTransferLoan_late_callbacks_cannot_publish_mutated_storage",
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "ConditionTransferLoan_commit_rejects_equal_metadata_archive_drift_after_flush",
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "Campaign528_malformed_committed_identity_returns_corrupt_read_without_breaking_List",
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "Attributes774_stale_authority_does_not_write",
    "Chummer.Tests.CharacterCreationEffectivePolicyTests."
    "ReceiptHistory4975_completed_display_mutation_retires_observation_after_restoration",
})
NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
RETAINED_FIXTURE_VARIABLE = "CHUMMER_RETAINED_SOURCES_FIXTURE"
RETAINED_PHASES = (
    "Chummer.Tests.FileWorkspaceStoreRetainedRuleSourceTests.RetainedSource_Phase1_publish_private_fixture",
    "Chummer.Tests.FileWorkspaceStoreRetainedRuleSourceTests.RetainedSource_Phase2_recover_private_fixture_in_fresh_process",
)
STANDING = (
    "CharacterFileServiceTests", "CharacterCreationPrerequisiteServiceTests",
    "CharacterCreationPrerequisiteDigestTests", "CharacterCreationContactsServiceTests",
    "CharacterCreationBootstrapServiceTests", "FileSystemCharacterSourceDataResolverTests",
    "CharacterCareerKarmaExpenseEditRulesTests", "CharacterCareerNuyenExpenseEditRulesTests",
    "CharacterCareerActiveSkillAdvanceRulesTests", "CharacterCareerSkillGroupAdvanceRulesTests",
    "CharacterCareerKnowledgeSkillAdvanceRulesTests", "CharacterCreationFinalizationServiceTests",
    "WorkspaceCharacterAfterRunRewardTests", "CharacterAfterRunSettlementRulesTests",
    "Sr6CoreProviderTests", "Sr6CareerAttributeAdvancementTests",
)


def write_json(path, value):
    path.write_text(json.dumps(value, indent=2) + "\n")


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def checked(command, **kwargs):
    return subprocess.check_output(command, text=True, timeout=120, **kwargs).strip()


def source_selection(root):
    spec = importlib.util.spec_from_file_location("preseal", root / "scripts/ai/runtime-source-preseal.py")
    preseal = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(preseal)
    changed = preseal.git(root, "diff", "--name-only", "--diff-filter=AMR", preseal.VERIFIED_MAIN,
                          "HEAD", "--", "Chummer.Tests").decode().splitlines()
    paths = sorted({p for p in changed if p.endswith(".cs")} |
                   {f"Chummer.Tests/{name}.cs" for name in STANDING})
    # Keep EXACT historical substring semantics, even a term matching no fixture.
    old_terms = sorted(set(preseal.affected_test_classes(root)) | set(STANDING))
    return paths, old_terms


def compile_discoverer(root, assembly, output, dotnet, sdk_version):
    version = checked([dotnet, "--version"], cwd=root)
    if version != sdk_version:
        raise ValueError(f"SDK mismatch: expected {sdk_version}, got {version}")
    sdk_lines = checked([dotnet, "--list-sdks"], cwd=root).splitlines()
    sdk = next(Path(line.split("[", 1)[1].rstrip("]")) / version for line in sdk_lines
               if line.startswith(version + " ["))
    sdk_root = sdk.parent.parent
    # The locked archive supplies its targeting pack and compiler; never restore a tool.
    packs = list((sdk_root / "packs/Microsoft.NETCore.App.Ref").glob("*/ref/net10.0"))
    if len(packs) != 1:
        raise ValueError("expected one .NET 10 reference pack in the isolated SDK")
    tool = output / "discoverer"
    tool.mkdir()
    references = sorted(packs[0].glob("*.dll"))
    for name in ("Microsoft.CodeAnalysis.dll", "Microsoft.CodeAnalysis.CSharp.dll"):
        path = sdk / "Roslyn/bincore" / name
        references.append(path)
        shutil.copy2(path, tool / name)
    model = assembly.parent / "Microsoft.VisualStudio.TestPlatform.ObjectModel.dll"
    references.append(model)
    shutil.copy2(model, tool / model.name)
    response = tool / "compile.rsp"
    response.write_text("\n".join(["-nologo", "-target:exe", f'-out:"{tool / "Discover.dll"}"'] +
                                  [f'-r:"{p}"' for p in references] +
                                  [f'"{root / "scripts/ai/DiscoverSourceTests.cs"}"']))
    print(checked([dotnet, str(sdk / "Roslyn/bincore/csc.dll"), "@" + str(response)], cwd=root), flush=True)
    shutil.copy2(assembly.with_suffix(".runtimeconfig.json"), tool / "Discover.runtimeconfig.json")
    return tool / "Discover.dll"


def discover(root, assembly, output, dotnet, sdk_version, paths):
    helper = compile_discoverer(root, assembly, output, dotnet, sdk_version)
    inputs = output / "source-files.json"
    write_json(inputs, paths)
    manifest = output / "discovery.json"
    print(checked([dotnet, str(helper), str(assembly), str(manifest), str(inputs), str(root)], cwd=root), flush=True)
    return json.loads(manifest.read_text())


def select_cases(discovery, old_terms):
    cases = discovery["cases"]
    ids = [row["id"] for row in cases]
    if not cases or len(set(ids)) != len(ids) or any(not x for x in ids):
        raise ValueError("empty discovery or duplicate/missing case IDs")
    fixtures = {row["fqn"].rsplit(".", 1)[0] for row in cases}
    required = set(discovery.get("required_fixtures", []))
    if required - fixtures:
        raise ValueError(f"declared test fixtures missing from discovery: {sorted(required - fixtures)}")
    actual = set()
    for path, declarations in discovery["fixtures"].items():
        matched = fixtures & set(declarations)
        if not matched:
            raise ValueError(f"no discovered fixture for selected source: {path}")
        actual.update(matched)
    old = {row["id"] for row in cases if any(term in row["fqn"] for term in old_terms)}
    selected = [row for row in cases if row["id"] in old or row["fqn"].rsplit(".", 1)[0] in actual]
    if not old or not selected:
        raise ValueError("empty historical or union selection")
    return sorted(selected, key=lambda row: (row["fqn"], row["id"])), old


def partition(cases):
    # Ordinary FQN filters select every DataRow declared by that method.
    # Small groups avoid argv/filter limits and distribute slow partial fixtures.
    methods = defaultdict(list)
    for row in cases:
        if not re.fullmatch(r"[A-Za-z_][A-Za-z_0-9.]*", row["fqn"]):
            raise ValueError(f"unsupported exact FQN filter: {row['fqn']}")
        methods[row["fqn"]].append(row)
    # These methods transport state between two test hosts, never within one.
    batches = [methods.pop(name) for name in RETAINED_PHASES if name in methods]
    # Put the known expensive work ahead of ordinary packs, largest row groups
    # first. Row count is only a deterministic ordering heuristic, not a timing
    # estimate. Starting it early exposes an indivisible slow method promptly
    # rather than leaving it behind cheap alphabetically earlier fixtures.
    isolated = [name for name in methods if name.rsplit('.', 1)[0] in METHOD_ISOLATED_FIXTURES]
    for name in sorted(isolated, key=lambda name: (-len(methods[name]), name)):
        group = sorted(methods.pop(name), key=lambda row: row['id'])
        if name in ROW_ISOLATED_METHODS:
            displays = [row["display"] for row in group]
            if any(not display.strip() or display != display.strip() for display in displays):
                raise ValueError(f"unusable DataRow display name: {name}")
            if len({display.casefold() for display in displays}) != len(group):
                raise ValueError(f"ambiguous DataRow display names: {name}")
            for row in group:
                if len(test_filter([row])) > 8192:
                    raise ValueError("one DataRow exceeds bounded filter length")
                batches.append([row])
            continue
        if len(test_filter(group)) > 8192:
            raise ValueError("one method exceeds the bounded filter length")
        batches.append(group)
    current = []
    for name in sorted(methods):
        group = sorted(methods[name], key=lambda row: row["id"])
        if current and (len({r['fqn'] for r in current}) >= 8 or len(current) + len(group) > 32
                        or len(test_filter(current + group)) > 8192):
            batches.append(current)
            current = []
        if len(test_filter(group)) > 8192:
            raise ValueError("one method exceeds the bounded filter length")
        current.extend(group)
    if current:
        batches.append(current)
    if Counter(row['id'] for batch in batches for row in batch) != Counter(row['id'] for row in cases):
        raise ValueError("partition is not exhaustive and disjoint")
    retained_dependencies(batches)
    return batches


def retained_dependencies(batches):
    phases = {}
    for index, rows in enumerate(batches):
        for row in rows:
            name = row['fqn']
            if name in RETAINED_PHASES:
                if len(rows) != 1 or name in phases:
                    raise ValueError("retained-source phases require separate single-row batches")
                phases[name] = index
    if phases and set(phases) != set(RETAINED_PHASES):
        raise ValueError("retained-source execution requires both phase 1 and phase 2")
    return [phases[name] for name in RETAINED_PHASES] if phases else []


def test_filter(cases):
    if len(cases) == 1 and cases[0]["fqn"] in ROW_ISOLATED_METHODS:
        row = cases[0]
        # MSTest exposes each DataRow's display string as its Name property.
        display = re.sub(r"([\\()&|=!~])", r"\\\1", row["display"])
        return f"(FullyQualifiedName={row['fqn']}&Name={display})"
    return "|".join("FullyQualifiedName=" + name for name in sorted({r["fqn"] for r in cases}))


def verify_trx(path, expected):
    root = ET.parse(path).getroot()
    summary = root.find("t:ResultSummary", NS)
    if summary is None or summary.get("outcome") != "Completed":
        raise ValueError("TRX did not complete")
    definitions = {}
    for definition in root.findall("t:TestDefinitions/t:UnitTest", NS):
        identity = definition.get("id")
        method = definition.find("t:TestMethod", NS)
        if not identity or identity in definitions or method is None:
            raise ValueError("duplicate or missing TRX definition")
        definitions[identity] = method.get("className", "").split(",")[0] + "." + method.get("name", "")
    expected_by_id = {row["id"]: row for row in expected}
    if len(expected_by_id) != len(expected) or not expected:
        raise ValueError("duplicate or empty expected selection")
    if set(definitions) != set(expected_by_id):
        raise ValueError("missing or unexpected TRX case definitions")
    seen, executions = set(), set()
    for result in root.findall("t:Results/t:UnitTestResult", NS):
        identity, execution = result.get("testId"), result.get("executionId")
        if identity not in expected_by_id or identity in seen or not execution or execution in executions:
            raise ValueError("duplicate, missing or unexpected TRX result")
        row = expected_by_id[identity]
        if (result.get("outcome") != "Passed" or definitions[identity] != row["fqn"]
                or result.get("testName") != row["display"]):
            raise ValueError(f"failed or mismatched TRX row: {row['fqn']} / {identity}")
        seen.add(identity)
        executions.add(execution)
    if seen != set(expected_by_id):
        raise ValueError("missing TRX result rows")
    counters = summary.find("t:Counters", NS)
    required = {"total": len(seen), "executed": len(seen), "passed": len(seen)}
    if counters is None or not required.keys() <= counters.attrib.keys():
        raise ValueError("missing TRX counters")
    if any(int(value) != required.get(name, 0) for name, value in counters.attrib.items()):
        raise ValueError("TRX counters disagree with passed rows")
    return seen


def capacity():
    cpus = min(len(os.sched_getaffinity(0)), int(checked(["nproc"])))
    available = int(next(line.split()[1] for line in Path('/proc/meminfo').read_text().splitlines()
                         if line.startswith('MemAvailable:'))) * 1024
    # Respect cgroup limits as well as affinity and available physical memory.
    quota = Path('/sys/fs/cgroup/cpu.max')
    if quota.exists():
        limit, period = quota.read_text().split()
        if limit != 'max':
            cpus = min(cpus, max(1, int(limit) // int(period)))
    mem = Path('/sys/fs/cgroup/memory.max')
    used = Path('/sys/fs/cgroup/memory.current')
    if mem.exists() and used.exists() and mem.read_text().strip() != 'max':
        available = min(available, int(mem.read_text()) - int(used.read_text()))
    gib = 1024 ** 3
    workers = min(MAX_WORKERS, cpus, max(0, (available - 2 * gib) // (2 * gib)))
    if workers < 1:
        raise ValueError("less than 2 GiB available per process after 2 GiB runner reserve")
    return {"cpus": cpus, "available_bytes": available, "workers": workers,
            "reserve_bytes": 2 * gib, "bytes_per_worker": 2 * gib}


def isolated_env(directory):
    env = os.environ.copy()
    for name in ('CHUMMER_STATE_PATH', 'CHUMMER_WORKSPACE_STORE_PATH', 'CHUMMER_AMENDS_PATH',
                 'CHUMMER_REQUIRE_CONTENT_BUNDLE', RETAINED_FIXTURE_VARIABLE):
        env.pop(name, None)
    for name, sub in {'HOME': 'home', 'USERPROFILE': 'home', 'DOTNET_CLI_HOME': 'dotnet-home',
                      'TMPDIR': 'tmp', 'TMP': 'tmp', 'TEMP': 'tmp', 'XDG_CONFIG_HOME': 'config',
                      'XDG_DATA_HOME': 'data', 'XDG_CACHE_HOME': 'cache',
                      'APPDATA': 'config', 'LOCALAPPDATA': 'data'}.items():
        path = directory / sub
        path.mkdir(exist_ok=True)
        env[name] = str(path)
    # Historical fixtures/digests remain immutable inputs. These two optional
    # variables are writable diagnostics/capture destinations, so privatize them.
    for name, sub in {'CHUMMER_IDENTITY809_PHASE_PATH': 'identity809-phases.log',
                      'CHUMMER_V1_HISTORY540_CAPTURE': 'history540-capture'}.items():
        if name in env:
            env[name] = str(directory / sub)
    # Preserve the locked SDK/package roots; never allow a child restore/build.
    env['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
    env['DOTNET_SKIP_FIRST_TIME_EXPERIENCE'] = '1'
    return env


def snapshot(root, assembly, destination):
    destination.mkdir()
    paths = subprocess.check_output(['git', 'ls-files', '-z'], cwd=root).decode().split('\0')
    for relative in filter(None, paths):
        path = root / relative
        if path.is_file():
            target = destination / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(path, target)
    # Only the existing compiled graph is copied. Real source data and test inputs
    # stay present at the same relative paths; no links to mutable shared work.
    relative = assembly.relative_to(root)
    shutil.copytree(assembly.parent, (destination / relative).parent, dirs_exist_ok=True)
    return relative


def stop_children(active):
    for process, *_ in active.values():
        try:
            os.killpg(process.pid, signal.SIGTERM)
        except ProcessLookupError:
            pass
    deadline = time.monotonic() + 10
    while active and time.monotonic() < deadline and any(p.poll() is None for p, *_ in active.values()):
        time.sleep(0.1)
    for process, log, *_ in active.values():
        # Kill the group even if its parent exited, so testhost grandchildren stop.
        try:
            os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
        process.wait(timeout=10)
        log.close()


def session_budget(rows, override=None):
    if override is not None:
        return override
    if len(rows) == 1:
        return SINGLE_CASE_SECONDS.get(rows[0]["fqn"], BATCH_SECONDS)
    return BATCH_SECONDS


def run_batches(batches, output, dotnet, seed, relative, workers,
                budget=BUDGET_SECONDS, batch_budget=None):
    start = time.monotonic()
    phases = retained_dependencies(batches)
    fixture_parent = output / 'retained-sources'
    fixture_root = (fixture_parent / 'fixture').resolve()
    pending = list(enumerate(batches))
    active, completed, seen = {}, [], set()
    next_report = start
    original_handlers = {}
    def interrupted(signum, frame):
        raise InterruptedError(f"source test scheduler received signal {signum}")
    for sig in (signal.SIGTERM, signal.SIGINT):
        original_handlers[sig] = signal.signal(sig, interrupted)
    def remaining_budget():
        remaining = budget - (time.monotonic() - start)
        if remaining <= 0:
            raise TimeoutError("source execution budget exhausted")
        return remaining
    try:
        if phases:
            # Create only the private parent. Phase 1 must create the unused root.
            fixture_parent.mkdir(mode=0o700)
        while pending or active:
            now = time.monotonic()
            if now - start >= budget:
                raise TimeoutError("source execution budget exhausted")
            while pending and len(active) < workers:
                ready = next((position for position, (index, _) in enumerate(pending)
                              if not phases or index != phases[1]
                              or any(item['batch'] == phases[0] for item in completed)), None)
                if ready is None:
                    break
                index, rows = pending.pop(ready)
                timeout = session_budget(rows, batch_budget)
                folder = output / f"batch-{index:04d}"
                folder.mkdir()
                work = folder / 'work'
                # Reflink when available; independent writable copies otherwise.
                subprocess.run(['cp', '-a', '--reflink=auto', str(seed), str(work)], check=True,
                               timeout=min(120, remaining_budget()))
                env = isolated_env(folder)
                if index in phases:
                    if index == phases[0] and os.path.lexists(fixture_root):
                        raise ValueError("retained-source phase 1 requires an unused fixture root")
                    env[RETAINED_FIXTURE_VARIABLE] = str(fixture_root)
                settings = ET.Element('RunSettings')
                config = ET.SubElement(settings, 'RunConfiguration')
                ET.SubElement(config, 'MaxCpuCount').text = '1'
                ET.SubElement(config, 'TargetFrameworkVersion').text = '.NETCoreApp,Version=v10.0'
                ET.SubElement(config, 'TestCaseFilter').text = test_filter(rows)
                ET.SubElement(config, 'TestSessionTimeout').text = str(max(1, int(min(timeout, remaining_budget()) * 1000)))
                settings_path = folder / 'batch.runsettings'
                ET.ElementTree(settings).write(settings_path, encoding='utf-8', xml_declaration=True)
                write_json(folder / 'expected.json', rows)
                log = (folder / 'vstest.log').open('w')
                command = [dotnet, 'vstest', str(work / relative), '--Settings:' + str(settings_path),
                           '--ResultsDirectory:' + str(folder), '--Logger:trx;LogFileName=results.trx']
                try:
                    remaining_budget()
                    process = subprocess.Popen(command, cwd=work, env=env, stdout=log,
                                               stderr=subprocess.STDOUT, start_new_session=True)
                except BaseException:
                    log.close()
                    raise
                active[index] = (process, log, time.monotonic(), folder, rows, timeout)
                print(f"batch {index}: started {len(rows)} rows; pid {process.pid}", flush=True)
                # Preserve actual method identities in the bounded job log even
                # if a timeout prevents VSTest from writing its original TRX.
                print(f"batch {index}: methods " + json.dumps(dict(sorted(Counter(
                    row['fqn'] for row in rows).items()))), flush=True)
            for index, (process, log, launched, folder, rows, timeout) in list(active.items()):
                code = process.poll()
                if code is None:
                    if time.monotonic() - launched > timeout:
                        raise TimeoutError(f"batch {index} exceeded {timeout}s")
                    continue
                if code:
                    raise RuntimeError(f"batch {index} VSTest exit {code}; see {folder / 'vstest.log'}")
                identities = verify_trx(folder / 'results.trx', rows)
                if identities & seen:
                    raise ValueError("results overlap between batches")
                seen.update(identities)
                completed.append({"batch": index, "rows": len(identities), "trx": str(folder / 'results.trx'),
                                  "sha256": sha(folder / 'results.trx'), "seconds": time.monotonic() - launched})
                stop_children({index: active[index]})
                del active[index]
                shutil.rmtree(folder / 'work')
                print(f"batch {index}: {len(identities)} passed; {len(seen)} rows verified", flush=True)
            if now >= next_report:
                print(f"progress: {len(completed)}/{len(batches)} batches; {len(active)} active; "
                      f"{int(time.monotonic() - start)}s elapsed / {budget}s limit", flush=True)
                next_report = now + 30
            if active:
                time.sleep(0.25)
        expected = [r['id'] for batch in batches for r in batch]
        if len(expected) != len(set(expected)) or seen != set(expected):
            raise ValueError("aggregate case coverage is not exact")
        remaining_budget()
        if phases:
            shutil.rmtree(fixture_parent)
        return completed
    finally:
        stop_children(active)
        if sys.exc_info()[0] is not None:
            for index, (_, _, _, folder, _, _) in active.items():
                print(f"batch {index}: incomplete; last VSTest output follows", flush=True)
                with (folder / 'vstest.log').open('rb') as stream:
                    stream.seek(max(0, stream.seek(0, 2) - 8192))
                    print(stream.read().decode('utf-8', errors='replace'), flush=True)
        for sig, handler in original_handlers.items():
            signal.signal(sig, handler)
        # Partial progress is diagnostic, never a successful TRX or gate receipt.
        write_json(output / 'progress.json', {
            "status": "incomplete" if sys.exc_info()[0] else "completed",
            "completed": completed,
            "unverified_batches": sorted(set(range(len(batches))) - {r['batch'] for r in completed}),
            "elapsed_seconds": time.monotonic() - start})


# Seconds per original batch, from the TRX start and finish times in Core
# runs 52137000413 and 52174876878. Use 52031838876 and 51995987106 only
# where those have no observation. Include individual methods with a sample
# of at least six minutes. Round the median to 30 seconds. Separately isolated
# DataRows each incur the estimate. These costs only affect placement.
# For the three newly split matrices apportion the observed batch time
# per original row, using 2700s as a lower bound for the timed-out batch.
HOSTED_METHOD_SECONDS: dict[str, float] = {
    # Placement estimate only. Round the interrupted batch's lower bound
    # of 2700 / 8 seconds up to the next half minute per scenario.
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Play_equipment_lends_only_one_calculation_to_a_fresh_preview_read": 360,
    # Run 52432804744. Previously unpriced single-method batches
    # (median start-to-pass at least six minutes, nearest 30 seconds).
    # Reserve one hour for the interrupted saved-metadata case. Its
    # unedited sibling alone took 2343 seconds on shard 10.
    "Chummer.Tests.CharacterCreationCompletionApplyTests.Composite89_magic_then_quality_edits_feed_a_fresh_finish": 390,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.CompletionReadback5035_equivalent_json_after_rename_reconciles_by_replay_without_republication": 450,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Initial_native_completion_refuses_changed_inputs_before_semantic_borrow": 270,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Initial_native_completion_replays_once_through_first_semantic_validation": 1230,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.LocalCaptureProjection_initial_Play_read_reuses_completion_replays_independently_and_refuses_source_tamper": 1170,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.LocalCaptureProjection_reference_disposal_and_cancellation_fences_do_not_replay": 780,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.PrivateWire654_review_requires_current_loadout_and_preserves_retained_choices": 360,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ProfileKnowledge971_default_nonempty_budget_uses_proposed_attributes_and_cold_execution": 360,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Reputation414_committed_copy_requires_full_inputs_retained_bytes_owner_parser_and_thread": 630,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Reputation414_committed_reuse_rechecks_capture_after_final_compilation": 600,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReviewedAmmo4731_native_Troll_first_Play_preserves_reviewed_load_and_reopens_the_same_Origin": 2340,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReviewedAmmo4731_native_Troll_saved_metadata_edit_before_first_Play_preserves_historical_completion_and_Origin": 3600,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReviewedAmmo4731_native_load_explicit_keep_preserves_stock_through_reviewed_completion": 870,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReviewedAmmo4731_native_load_two_compatible_weapons_share_stock_through_reviewed_completion": 750,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReviewedLatency4719_genuine_Complete_Apply_profiles_admission_and_durable_readback": 390,
    "Chummer.Tests.InitialEdgeTests.Native_manual_purchased_ammunition_reload_settles_once_and_reopens_without_dispatch": 360,
    "Chummer.Tests.InitialEdgeTests.Pending_reserve_plan_refuses_metadata_without_an_active_runner_entry": 390,
    "Chummer.Tests.CharacterCreationCompletionApplyTests.Composite89_nonempty_stage_edit_preserves_paid_choices_and_cold_finish": 420,
    "Chummer.Tests.CharacterCreationCompletionApplyTests.Composite89_selected_current_source_byte_drift_rejects_old_preview": 420,
    "Chummer.Tests.CharacterCreationCompletionApplyTests.Composite89_stage_atomic_fault_preserves_history_and_exact_replay": 510,
    "Chummer.Tests.CharacterCreationCompletionApplyTests.Composite89_stage_edit_readmits_retained_lifestyle_inputs_without_rewriting_history": 420,
    "Chummer.Tests.CharacterCreationCompletionApplyTests.Composite89_stage_owner_ABA_or_source_loss_refuses_without_write": 1230,
    "Chummer.Tests.CharacterCreationCompletionApplyTests.Draft67_successive_saves_cold_reads_and_lookups_replay_each_entry_once": 390,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Attributes774_budget_and_contextless_refuse_but_reduction_succeeds": 390,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Attributes774_full_draft_reprices_requested_attribute_preserves_origins_and_cold_retry": 810,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Attributes774_later_ordinary_skills_receipt_retains_exact_attribute_origin_and_current_projection": 450,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Attributes774_manual_replacement_preserves_exact_choices_and_replays_cold_point_exchange": 2070,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Attributes774_manual_replacement_preserves_exact_choices_and_replays_cold_reallocation": 1440,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Attributes774_manual_replacement_preserves_exact_choices_and_replays_cold_reduction": 1590,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Attributes774_manual_replacement_preserves_exact_choices_and_replays_cold_retained_zero": 1560,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.CalculationRecovery4769_live_phases_and_committed_replay_cannot_supply_calculation_history": 420,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.CalculationRecovery4769_mismatched_receipt_is_rejected": 390,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.CalculationRecovery4769_prospective_receipt_preserves_independent_prior_draft_history": 450,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Campaign518_current_character_must_keep_finalization_native_identity_and_retained_sources": 720,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Campaign518_new_apply_still_checks_live_authority_after_temp_flush": 360,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Campaign518_post_replace_diagnostic_fault_and_exact_retry_do_not_reapply_or_reauthorize": 420,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Campaign518_private_history_mismatch_is_not_repaired_from_public_archive": 870,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Campaign518_source_backed_finalization_cold_local_read_and_existing_Career_writer": 600,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.CampaignDraft550_cold_private_record_damage_fails_closed": 450,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.CampaignDraft550_successive_drafts_and_Career_keep_private_history_without_granting_live_permission": 840,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Campaign_archive_without_campaign_XML_refuses_fresh_initiation_and_preserves_receipts": 570,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.CompletionReadback5035_completed_display_cached_replay_still_checks_sources_after_validation": 780,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.CompletionReadback5035_post_rename_tamper_cannot_acknowledge_from_memory_or_replay": 570,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.CompletionReadback5035_retained_source_changed_after_immediate_auxiliary_validation_hides_receipt": 750,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.CompletionReadback5035_verified_save_acknowledges_without_historical_replay_then_cold_read_replays_once": 330,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Composite897_SumToTen_private_Draft_observation_preserves_capture_identity_with_selection": 600,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Composite897_SumToTen_private_Draft_observation_preserves_capture_identity_without_selection": 480,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ConditionReadReuse_claimed_write_lends_history_but_rechecks_sources_after_flush": 1620,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ConditionReadReuse_lends_bounded_history_only_within_one_read_and_rejects_exact_byte_drift": 2070,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ConditionTransferLoan_claim_keeps_both_fresh_final_evaluations_after_callbacks": 1920,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ConditionTransferLoan_claim_skips_only_preparation_pairs_and_cannot_authorize_reentrant_writes": 1530,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ConditionTransferLoan_commit_rejects_equal_metadata_archive_drift_after_flush": 1200,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ConditionTransferLoan_late_callbacks_cannot_publish_mutated_storage": 1470,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ConditionTransferLoan_mutable_queries_keep_fallback_refusal_before_claim_or_intent": 1890,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ConditionTransferLoan_returning_final_after_callback_cannot_publish_changed_authority": 1620,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.HistoryPricing747_altered_references_or_historical_snapshot_refuse_actual_review_and_apply": 390,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.HistoryPricing747_history_does_not_authorize_current_campaign_source_owner_or_revision": 960,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.HistoryPricing747_second_draft_prices_current_attributes_and_preserves_exact_cold_history": 1230,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.HistoryPricing747_second_draft_prices_current_attributes_and_preserves_exact_cold_history_V4": 1380,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Identity809_invalid_retained_history_is_unavailable_without_rewriting": 360,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Identity841_public_draft_review_replays_history_in_each_fresh_operation": 420,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Initiative886_legacy_caps_preserve_mechanics_but_change_exact_source": 390,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Initiative886_private_draft_paid_rebase_retains_v4_and_reopens_without_live_sources": 330,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Initiative925_committed_v4_complete_retry_requires_genuine_complete_and_reconciles_before_refusal": 1380,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.LeasedProjection_Reserve_late_fault_after_flush_cannot_publish_or_commit": 1800,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.LeasedProjection_canceled_previews_and_late_write_faults_cannot_publish_or_reuse_calculation": 2250,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.LeasedProjection_late_retained_source_drift_refuses_result_and_next_operation_replays": 2100,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.LeasedProjection_mutable_parser_drift_after_validation_cannot_borrow_completed_projection": 1320,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.LocalCaptureProjection_changed_retained_inputs_cannot_borrow_or_revive_the_projection": 450,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.LocalCaptureProjection_completed_decode_and_admission_replay_once_with_the_same_results": 960,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.LocalCaptureProjection_mutable_parser_falls_back_to_replay_and_observes_changed_answers": 660,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.LocalCaptureStoreProjection_late_retained_input_change_refuses_before_target_replacement": 780,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.LocalCaptureStoreProjection_same_store_confirm_reuses_until_publication_and_reopens_independently": 2010,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.MutableQueries4846_immutable_and_injected_parsers_commit_once_and_revalidate_archive": 2040,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.MutableQueries4846_parser_drift_after_selected_capture_refuses_projection_before_archive_issue": 690,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.MutableQueries4846_same_wrapper_changed_answers_reject_prior_projection_without_commit_or_retry": 1200,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.OwnerRecovery425_Cash_review_and_real_finalization_preserve_owner_draft_lookup": 390,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.OwnerRecovery425_Next_lookup_rechecks_same_length_tampered_or_missing_sidecar": 780,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Persistence418_real_finalization_retains_its_source_and_original_draft_baselines": 600,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.PrivateWire654_import_rejects_bad_closure_even_with_recomputed_transport_identity": 540,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.PrivateWire654_real_second_Draft_after_edit_and_Career_preserve_exact_history_through_private_wire": 1050,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ProfileAttributes993_canonical_paid_and_zero_targets_reexecute_full_and_selected": 360,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReceiptHistory4975_completed_display_cancellation_or_disposal_cannot_revive_calculation": 870,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReceiptHistory4975_completed_display_mutation_retires_observation_after_restoration": 390,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReceiptHistory4975_completed_display_replays_once_across_leases_and_detaches_returned_graphs": 1020,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReceiptHistory4975_completed_stateless_SR5_cold_reads_each_validate_archive_once": 420,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReceiptHistory4975_equal_copy_sharing_mutated_archive_data_cannot_reuse_history": 330,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReceiptHistory4975_later_V4_writer_replays_candidate_once_and_rejects_mismatched_current_identities": 750,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReceiptHistory4975_mutable_parser_changed_answers_do_not_reuse_prior_read_history": 960,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReceiptHistory4975_replaced_content_owner_or_history_cannot_inherit_receipt_proof": 930,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReceiptHistory4975_retained_source_changed_after_auxiliary_validation_hides_completed_read": 390,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.RejectedLoad4743_Final_graph_and_deltas_reject_changed_load_or_ambiguous_proof_without_assignments": 420,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Retained_natural_recovery_cancellation_while_queued_returns_unknown_without_publication": 1560,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReviewedAmmo4731_initial_round_survives_review_completion_and_Career_apply": 810,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReviewedAmmo4731_native_Troll_mixed_Knife_and_ready_sidearm_confirm_and_apply_with_both_weapons": 1440,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReviewedApply4637_denial_consumes_genuine_Complete_review_without_mutation": 480,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReviewedApply4637_published_Complete_V4_consumer_V5_commits_fresh_once": 420,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.ReviewedRecovery_Complete_Apply_first_Reserve_retains_history_and_original_after_reopen": 1950,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.RiggerTransportDrone_native_resources_A_mundane_starter_equipment_completes_applies_and_reopens": 1140,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Sourcebooks800_real_bootstrap_current_and_selected_cold_replay_filter_identity": 540,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Sources839_V3_attribute_rebase_keeps_schema_books_and_exact_cold_history": 540,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Sources839_V3_private_Draft_observation_transfer_preserves_capture_identity_linked_with_selection": 510,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Sources839_V3_private_Draft_observation_transfer_preserves_capture_identity_linked_without_selection": 510,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Sources839_V3_private_Draft_observation_transfer_preserves_capture_identity_local_with_selection": 540,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Sources839_V3_private_Draft_observation_transfer_preserves_capture_identity_local_without_selection": 390,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.VerifiedArchive4807_verified_calculation_rejects_foreign_identity_and_cannot_retry": 540,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.VerifiedArchive4807_verified_review_rechecks_changes_after_temp_flush_without_commit_or_replay": 720,
    "Chummer.Tests.CharacterCreationEffectivePolicyTests.Wizard_cancellation_while_queued_does_not_publish": 1020,
    "Chummer.Tests.CharacterSr5NaturalRecoveryTransactionTests.Calendar_edit_is_refused_before_mutation_and_recovery_can_cancel_after_reopen": 390,
    "Chummer.Tests.CharacterSr5NaturalRecoveryTransactionTests.Retained_complete_reuses_only_preparation_and_preserves_final_fences": 1230,
    "Chummer.Tests.InitialEdgeTests.Interrupted_reserve_refuses_missing_mismatched_or_uncertain_evidence": 450,
    "Chummer.Tests.InitialEdgeTests.Native_session_recovery_review_matches_uncached_quote_and_rechecks_owner": 420,
    "Chummer.Tests.InitialEdgeTests.No_effect_retry_preserves_retained_archive_bytes_when_evidence_conflicts": 630,
    "Chummer.Tests.InitialEdgeTests.No_effect_retry_rechecks_canonical_evidence_even_after_archive_acknowledgement": 540,
    "Chummer.Tests.InitialEdgeTests.Ordinary_entry_paths_preserve_actual_flushed_recovery_records": 510,
    "Chummer.Tests.InitialEdgeTests.Recovery_archive_protected_bytes_carry_the_real_lifecycle_through_terminal_ack": 540,
    "Chummer.Tests.InitialEdgeTests.Recovery_journal_holds_bytes_and_rows_through_cold_lifecycle_and_competing_appends": 630,
    "Chummer.Tests.InitialEdgeTests.Session_recovery_already_has_current_capture_and_refuses_metadata_without_retained_side_effects": 630,
    "Chummer.Tests.InitialEdgeTests.Terminal_postimage_refuses_metadata_until_journal_and_archive_acknowledge": 540,
    "Chummer.Tests.InitialEdgeTests.Unacknowledged_terminal_recovery_keeps_capture_custody_and_refuses_mutation_until_original_receipt_is_recovered": 360,
    "Chummer.Tests.InitialEdgeTests.Unacknowledged_terminal_recovery_refuses_specialization_until_the_original_receipt_is_recovered": 540,
    "Chummer.Tests.InitialEdgeTests.Unreadable_or_unproven_continuation_archive_refuses_metadata_and_preserves_evidence": 420,
}


def hosted_partition(batches):
    """Distribute whole batches; the two dependent hosts stay on one runner."""
    if not batches or any(not batch for batch in batches):
        raise ValueError('empty hosted batch selection')
    phases = retained_dependencies(batches)
    groups = ([phases] if phases else []) + [[i] for i in range(len(batches)) if i not in phases]
    shards = [[] for _ in range(min(HOSTED_SHARDS, len(groups)))]
    for group in groups:
        target = min(range(len(shards)), key=lambda i: (len(shards[i]), i))
        shards[target].extend(group)

    methods = [sorted({row['fqn'] for row in batch}) for batch in batches]
    if not any(name in HOSTED_METHOD_SECONDS for names in methods for name in names):
        return shards
    seconds = [sum(HOSTED_METHOD_SECONDS.get(name, 1) for name in names) for names in methods]
    remaining = list(map(len, shards))
    shards = [[] for _ in shards]
    assigned_seconds = [0.0 for _ in shards]
    pending_phases = bool(phases)
    for group in sorted(groups, key=lambda group: -sum(seconds[i] for i in group)):
        candidates = [i for i in range(len(shards)) if remaining[i] >= len(group)]
        if pending_phases and len(group) == 1:
            # Even a cheap dependency pair must still fit after heavier groups.
            room = [i for i in range(len(shards)) if remaining[i] >= len(phases)]
            if len(room) == 1 and remaining[room[0]] == len(phases):
                candidates.remove(room[0])
        # Count-balanced rounds spread unknown work; measured load breaks ties.
        target = min(candidates, key=lambda i: (len(shards[i]), assigned_seconds[i], i))
        shards[target].extend(group)
        remaining[target] -= len(group)
        assigned_seconds[target] += sum(seconds[i] for i in group)
        if group == phases:
            pending_phases = False
    for shard in shards:
        # Restore source batch order, keeping the dependency pair in phase order.
        shard.sort(key=lambda i: (min(phases), phases.index(i)) if i in phases else (i, 0))
    return shards


def hosted_run():
    run = {key: os.environ.get(key, '') for key in ('GITHUB_RUN_ID', 'GITHUB_RUN_ATTEMPT')}
    if any(not re.fullmatch(r'[1-9][0-9]*', value) for value in run.values()):
        raise ValueError('hosted execution requires the current Actions run and attempt')
    return run


def prepare_hosted(plan, seed, relative, output):
    if os.environ.get('GITHUB_SHA') != plan['source_commit']:
        raise ValueError('hosted source differs from Actions authority SHA')
    plan['hosted'] = {'version': 1, 'run': hosted_run(), 'workers': 1,
                      'shards': hosted_partition(plan['batches']), 'assembly_relative': relative.as_posix()}
    with tarfile.open(output / 'seed.tar.gz', 'w:gz', compresslevel=1) as archive:
        archive.add(seed, arcname='seed')
    plan['hosted']['seed_sha256'] = sha(output / 'seed.tar.gz')
    write_json(output / 'plan.json', plan)
    matrix = {'include': [{'shard': i} for i in range(len(plan['hosted']['shards']))]}
    with Path(os.environ['GITHUB_OUTPUT']).open('a') as stream:
        stream.write('plan-sha256=' + sha(output / 'plan.json') + '\n')
        stream.write('matrix=' + json.dumps(matrix, separators=(',', ':')) + '\n')
    shutil.rmtree(seed)
    print(f"Prepared {len(matrix['include'])} serial hosted shards; no test execution claimed.", flush=True)


def load_hosted_bundle(root, bundle, plan_hash):
    platforms.require_hex(plan_hash, 64, 'hosted plan hash')
    if sha(bundle / 'plan.json') != plan_hash:
        raise ValueError('hosted plan hash mismatch')
    plan = platforms.strict_json((bundle / 'plan.json').read_bytes())
    discovery = platforms.strict_json((bundle / 'discovery.json').read_bytes())
    hosted = plan['hosted']
    if (plan['plan_only'] or plan['sdk'] != SDK or hosted['version'] != 1 or hosted['workers'] != 1
            or hosted['run'] != hosted_run() or plan['source_commit'] != os.environ.get('GITHUB_SHA')
            or plan['source_commit'] != checked(['git', 'rev-parse', 'HEAD'], cwd=root)
            or plan['budget_seconds'] != BUDGET_SECONDS or plan['batch_budget_seconds'] != BATCH_SECONDS
            or plan.get('single_case_seconds') != SINGLE_CASE_SECONDS):
        raise ValueError('hosted run/source/recipe mismatch')
    paths, old = source_selection(root)
    if platforms.strict_json((bundle / 'source-files.json').read_bytes()) != paths or old != plan['old_terms']:
        raise ValueError('hosted source selection mismatch')
    selected, previous = select_cases(discovery, old)
    linux, windows = platforms.partition_platforms(selected)
    if (plan['selected'] != selected or plan['historical_ids'] != sorted(previous)
            or plan['historical_rows'] != len(previous) or plan['union_rows'] != len(selected)
            or plan['added_rows'] != len(selected) - len(previous) or plan['linux_rows'] != len(linux)
            or plan['windows_required'] != windows or plan['batches'] != partition(linux)
            or hosted['shards'] != hosted_partition(plan['batches'])
            or any(plan[key] != discovery[key] for key in ('assembly_sha256', 'adapter_sha256'))):
        raise ValueError('hosted discovery/partition coverage mismatch')
    relative = Path(hosted['assembly_relative'])
    if relative != Path('Chummer.Tests/bin/Release/net10.0/Chummer.Tests.dll'):
        raise ValueError('unexpected hosted assembly path')
    if sha(bundle / 'seed.tar.gz') != hosted['seed_sha256']:
        raise ValueError('hosted seed archive mismatch')
    seed = bundle / 'seed'
    if seed.exists():
        raise ValueError('hosted seed destination already exists')
    with tarfile.open(bundle / 'seed.tar.gz') as archive:
        for member in archive.getmembers():
            name = Path(member.name)
            if (name.is_absolute() or '..' in name.parts or not name.parts or name.parts[0] != 'seed'
                    or not (member.isfile() or member.isdir())):
                raise ValueError('unsafe hosted seed archive member')
        archive.extractall(bundle, filter='data')
    if platforms.bind_candidate_inputs(root, seed, relative, plan, SDK) != plan['inputs']:
        raise ValueError('hosted candidate inputs mismatch')
    return plan, seed, relative


def run_hosted_shard(root, plan, plan_hash, seed, relative, shard, output):
    assignments = plan['hosted']['shards']
    if type(shard) is not int or not 0 <= shard < len(assignments):
        raise ValueError('invalid hosted shard')
    dotnet = str(Path(shutil.which('dotnet')).resolve())
    if checked([dotnet, '--version'], cwd=root) != SDK:
        raise ValueError('hosted SDK mismatch')
    resources = capacity()  # Still fail closed on insufficient runner memory.
    indices = assignments[shard]
    batches = [plan['batches'][i] for i in indices]
    completed = run_batches(batches, output, dotnet, seed, relative, workers=1)
    if platforms.bind_candidate_inputs(root, seed, relative, plan, SDK) != plan['inputs']:
        raise ValueError('candidate inputs changed during hosted execution')
    # Portable paths refer only to this shard's original TRX files. Global batch
    # indices are restored here; local scheduler progress remains diagnostic.
    for receipt in completed:
        receipt['batch'] = indices[receipt['batch']]
        receipt['trx'] = Path(receipt['trx']).relative_to(output).as_posix()
    write_json(output / 'shard.json', {'outcome': 'Passed', 'shard': shard,
               'plan_sha256': plan_hash, 'inputs': plan['inputs'], 'run': plan['hosted']['run'],
               'workers': 1, 'resources': resources, 'completed': completed})


def aggregate_hosted(plan, plan_hash, results, output):
    """Qualify only original rows, never a shard's claimed success/count alone."""
    (output / 'windows-selection.json').unlink(missing_ok=True)
    (output / 'linux-summary.json').unlink(missing_ok=True)
    assignments = plan['hosted']['shards']
    run = plan['hosted']['run']
    prefix = f"core-linux-{run['GITHUB_RUN_ID']}-{run['GITHUB_RUN_ATTEMPT']}-"
    folders = {prefix + str(i) for i in range(len(assignments))}
    if not results.is_dir() or {p.name for p in results.iterdir()} != folders:
        raise ValueError('missing or unexpected hosted shard artifacts')
    completed = []
    for shard, indices in enumerate(assignments):
        folder = results / (prefix + str(shard))
        receipt = platforms.strict_json((folder / 'shard.json').read_bytes())
        if (receipt['outcome'] != 'Passed' or type(receipt['shard']) is not int or receipt['shard'] != shard
                or receipt['plan_sha256'] != plan_hash or receipt['inputs'] != plan['inputs']
                or receipt['run'] != plan['hosted']['run'] or receipt['workers'] != 1):
            raise ValueError('hosted shard authority mismatch')
        actual = [r['batch'] for r in receipt['completed']]
        if any(type(i) is not int for i in actual) or Counter(actual) != Counter(indices):
            raise ValueError('hosted shard batch coverage mismatch')
        for item in receipt['completed']:
            local = indices.index(item['batch'])
            path = folder / f'batch-{local:04d}' / 'results.trx'
            if (item['trx'] != f'batch-{local:04d}/results.trx' or path.is_symlink()
                    or any(parent.is_symlink() for parent in path.parents)):
                raise ValueError('unsafe or misassigned hosted TRX path')
            completed.append({**item, 'trx': str(path)})
    linux, windows = platforms.verify_linux_originals(plan['selected'], plan['batches'], completed, verify_trx)
    write_json(output / 'windows-selection.json', {'inputs': plan['inputs'], 'cases': windows})
    write_json(output / 'linux-summary.json', {'outcome': 'Passed', 'plan_sha256': plan_hash,
               'inputs': plan['inputs'], 'linux_rows': len(linux), 'windows_rows_pending': len(windows),
               'shards': len(assignments), 'completed': completed})
    print(f'{len(linux)} Linux rows verified across {len(assignments)} shards; '
          f'{len(windows)} Windows rows still required.', flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--repo-root', type=Path, default=Path.cwd())
    parser.add_argument('--assembly', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--plan-only', action='store_true')
    parser.add_argument('--hosted-windows', action='store_true',
                        help='verify the Linux results and export the selected native cases for the Windows Actions job')
    parser.add_argument('--reconcile', action='store_true', help='recheck preserved Linux originals and live owner status; no execution')
    parser.add_argument('--sdk-version', default=SDK, help='override only for explicit cached-binary discovery')
    hosted = parser.add_mutually_exclusive_group()
    hosted.add_argument('--prepare-hosted', action='store_true')
    hosted.add_argument('--run-shard', type=int)
    hosted.add_argument('--aggregate-hosted', action='store_true')
    parser.add_argument('--bundle', type=Path)
    parser.add_argument('--plan-sha256')
    parser.add_argument('--shard-results', type=Path)
    args = parser.parse_args()
    root, assembly, output = args.repo_root.resolve(), args.assembly.resolve(), args.output.resolve()
    hosted_mode = args.prepare_hosted or args.run_shard is not None or args.aggregate_hosted
    if hosted_mode and (args.plan_only or args.reconcile or args.hosted_windows or args.sdk_version != SDK):
        parser.error('hosted modes require exact SDK and cannot combine with legacy modes')
    if args.run_shard is not None or args.aggregate_hosted:
        if not args.bundle or not args.plan_sha256 or (args.aggregate_hosted and not args.shard_results):
            parser.error('hosted execution requires bundle, plan hash and aggregate shard results')
        plan, seed, relative = load_hosted_bundle(root, args.bundle.resolve(), args.plan_sha256)
        output.mkdir(parents=True, exist_ok=False)
        if args.aggregate_hosted:
            aggregate_hosted(plan, args.plan_sha256, args.shard_results.resolve(), output)
            # Only exact Linux coverage releases the original graph to Windows.
            with tarfile.open(output / 'graph.tar.gz', 'w:gz', compresslevel=1) as archive:
                archive.add((seed / relative).parent, arcname='.')
        else:
            run_hosted_shard(root, plan, args.plan_sha256, seed, relative, args.run_shard, output)
        return
    if args.sdk_version != SDK and not args.plan_only:
        parser.error('execution requires the locked SDK')
    if args.reconcile:
        if args.plan_only:
            parser.error('cannot reconcile a discovery-only plan')
        plan = platforms.strict_json((output / 'plan.json').read_bytes())
        progress = platforms.strict_json((output / 'progress.json').read_bytes())
        if plan['plan_only'] or progress['incomplete']:
            raise ValueError('only completed Linux execution can be reconciled')
        inputs = platforms.bind_candidate_inputs(root, output / 'seed', assembly.relative_to(root), plan, SDK)
        if platforms.status_description(inputs, plan['windows_required']) != platforms.status_description(
                plan['inputs'], plan['windows_required']):
            raise ValueError('candidate inputs changed since Linux execution')
        finish_coverage(output, {**plan, 'inputs': inputs}, progress['completed'])
        return
    output.mkdir(parents=True, exist_ok=False)
    dotnet = str(Path(shutil.which('dotnet')).resolve())
    paths, old = source_selection(root)
    discovery = discover(root, assembly, output, dotnet, args.sdk_version, paths)
    selected, previous = select_cases(discovery, old)
    local, windows = platforms.partition_platforms(selected)
    batches = partition(local)
    resources = capacity()
    plan = {"source_commit": checked(['git', 'rev-parse', 'HEAD'], cwd=root), "sdk": args.sdk_version,
            "assembly": str(assembly), "assembly_sha256": discovery['assembly_sha256'],
            "adapter_sha256": discovery['adapter_sha256'], "resources": resources,
            "historical_rows": len(previous), "union_rows": len(selected), "added_rows": len(selected) - len(previous),
            "historical_ids": sorted(previous), "old_terms": old, "batches": batches,
            "selected": selected, "linux_rows": len(local), "windows_required": windows,
            "budget_seconds": BUDGET_SECONDS, "batch_budget_seconds": BATCH_SECONDS,
            "single_case_seconds": SINGLE_CASE_SECONDS,
            "plan_only": args.plan_only}
    write_json(output / 'plan.json', plan)
    print(f"plan: {len(previous)} original + {len(selected)-len(previous)} added = {len(selected)} rows; "
          f"{len(batches)} Linux batches ({len(local)} rows), {len(windows)} Windows rows; resources {resources}", flush=True)
    if args.plan_only:
        print('Discovery/partition only: no tests executed; binary is not attested to source HEAD.', flush=True)
        return
    seed = output / 'seed'
    relative = snapshot(root, assembly, seed)
    plan['inputs'] = platforms.bind_candidate_inputs(root, seed, relative, discovery, args.sdk_version)
    if args.prepare_hosted:
        prepare_hosted(plan, seed, relative, output)
        return
    write_json(output / 'plan.json', plan)
    # Existing CI logs carry the measured public source/compiled hashes and
    # selected Windows test identities to the release controller. Keep host paths private.
    print("Native Windows inputs " + json.dumps({
        'plan_only': False, 'selected': [{'fqn': row['fqn'], 'display': row['display'], 'id': row['id']}
                                        for row in windows], 'inputs': plan['inputs']},
        sort_keys=True, separators=(',', ':')), flush=True)
    completed = run_batches(batches, output, dotnet, seed, relative, resources['workers'])
    if platforms.bind_candidate_inputs(root, seed, relative, discovery, args.sdk_version) != plan['inputs']:
        raise ValueError('candidate inputs changed during Linux execution')
    if args.hosted_windows:
        linux, windows = platforms.verify_linux_originals(selected, batches, completed, verify_trx)
        write_json(output / 'windows-selection.json', {'inputs': plan['inputs'], 'cases': windows})
        print(f'{len(linux)} Linux rows passed. The Windows job runs the {len(windows)} NTFS rows.', flush=True)
    else:
        finish_coverage(output, plan, completed)
    shutil.rmtree(seed)


def finish_coverage(output, plan, completed):
    # Useful Linux execution completes even if native authority is unavailable.
    # Reconciliation rereads original TRX; counts alone can never qualify it.
    (output / 'summary.json').unlink(missing_ok=True)
    coverage = platforms.assess_coverage(plan['selected'], plan['batches'], completed, verify_trx, plan['inputs'])
    write_json(output / 'platform-coverage.json', coverage)
    if coverage['outcome'] != 'Passed':
        raise ValueError(f"{coverage['linux_rows']} Linux rows passed; {coverage['required_rows'] - coverage['linux_rows']} native Windows rows unverified: "
                         + coverage['windows']['reason'])
    write_json(output / 'summary.json', {"outcome": "Passed", "rows": len(plan['selected']), "batches": completed,
                                       "assembly_sha256": plan['assembly_sha256'], "windows": coverage['windows']})
    print(f"All {len(plan['selected'])} selected rows covered by Linux originals and verified owner native status.", flush=True)


if __name__ == '__main__':
    main()
