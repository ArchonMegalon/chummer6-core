"""Exact platform coverage. CI reads owner statuses; original receipts remain private.

A hash is an input identity, not execution authority. Only the authenticated
owner's latest status can attest the private Friday run. This module cannot post.
"""
from __future__ import annotations

from collections import Counter
import argparse
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import urllib.request


AMEND = "Chummer.Tests.FileWorkspaceStoreAppliedAmend9976Tests.OrdinaryWindows9981_"
ORIGIN = ("Chummer.Tests.FileWorkspaceStoreOriginEnrollment9984Tests."
          "Origin9992_Windows_immutable_enrollment_custody_reopens_without_a_directory_callback")
WINDOWS_METHOD_ROWS = {
    AMEND + "Publication_boundary_keeps_original_and_recovers_same_operation": 4,
    AMEND + "Durable_journal_repairs_lost_rename_and_dependencies_without_new_history": 1,
    AMEND + "Linked_owner_durable_journal_repairs_without_new_history": 1,
    AMEND + "Recovery_failure_missing_target_and_changed_slot_never_recreate": 1,
    AMEND + "Final_target_deletion_and_ancestor_substitution_are_refused": 1,
    AMEND + "Journal_reparse_and_tampered_commit_are_refused": 1,
    ORIGIN: 1,
}
INPUT_HASHES = {
    "recipe_sha256", "source_manifest_sha256", "compiled_graph_sha256",
    "fixture_manifest_sha256", "assembly_sha256", "adapter_sha256",
}
INPUT_KEYS = INPUT_HASHES | {"repository", "source_commit", "source_tree", "sdk"}
REPOSITORY = "ArchonMegalon/chummer6-core"
OWNER = {"login": "ArchonMegalon", "id": 11421547}
CONTEXT = "chummer/core-native-windows"
def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def manifest_hash(root, names):
    """Hash exact relative names and bytes; missing/linked inputs cannot be bound."""
    root = Path(root)
    inventory = []
    for name in sorted(names):
        if not isinstance(name, str) or Path(name).is_absolute() or '..' in Path(name).parts:
            raise ValueError("unsafe candidate input path")
        path = root / name
        if (path.is_symlink() or not path.is_file()
                or any(parent.is_symlink() for parent in path.parents)):
            raise ValueError(f"missing or linked candidate input: {name}")
        inventory.append([name, digest(path.read_bytes())])
    if not inventory:
        raise ValueError("empty candidate input inventory")
    return digest(json.dumps(inventory, ensure_ascii=True, separators=(',', ':')).encode())


def tree_files(root):
    root = Path(root)
    if root.is_symlink() or not root.is_dir():
        raise ValueError("missing or linked candidate input directory")
    paths = list(root.rglob('*'))
    if any(path.is_symlink() for path in paths):
        raise ValueError("linked candidate input directory member")
    return [p.relative_to(root).as_posix() for p in paths if p.is_file()]


def bind_candidate_inputs(root, seed, relative, discovery, sdk):
    """Bind the actual immutable Linux seed, never a proof's claimed inputs.

    Source/recipe must be committed. The trusted controller still owns the
    compiler-to-source attestation; a source hash alone cannot establish that.
    All native dependencies and XML fixture trees are covered, not just tests.
    """
    def git(*args):
        return subprocess.check_output(['git', '--no-optional-locks', *args], cwd=root, timeout=120).decode().strip()
    commit = git('rev-parse', 'HEAD')
    tree = git('rev-parse', commit + '^{tree}')
    try:
        subprocess.run(['git', '--no-optional-locks', 'diff', '--quiet', commit, '--'], cwd=root, check=True, timeout=120)
    except subprocess.CalledProcessError as error:
        if error.returncode != 1:
            raise
        # Report only paths, never a diff that could disclose local input values.
        changed = subprocess.check_output(
            ['git', '--no-optional-locks', 'diff', '--name-only', '--no-renames',
             '--no-ext-diff', '--no-textconv', '-z', commit, '--'], cwd=root, timeout=120,
        ).decode().split('\0')
        raise ValueError('uncommitted tracked candidate inputs: ' +
                         json.dumps([name for name in changed if name], ensure_ascii=True)) from None
    source_files = [name for name in git('ls-files', '-z').split('\0') if name]
    recipe = ['scripts/ai/run-source-regressions.py', 'scripts/ai/source_regression_platforms.py',
              'scripts/ai/DiscoverSourceTests.cs', '.github/workflows/package-plane.yml']
    if not set(recipe) <= set(source_files):
        raise ValueError("uncommitted source regression recipe")
    # Detect a source/snapshot change between the clean-check and private copy.
    source_hash = manifest_hash(seed, source_files)
    if source_hash != manifest_hash(root, source_files):
        raise ValueError("source changed while snapshotting candidate inputs")
    graph = (seed / relative).parent
    fixture_hashes = {}
    for name, default, trees in (
        ('CHUMMER_AMEND9967_FIXTURE', seed / 'Chummer.Tests/TestData/AppliedAmend9967',
         ('baseline/customdata', 'amended/customdata', 'initialize/data')),
        ('CHUMMER_AMEND9976_BASE_SOURCES', seed / 'Chummer', ('data', 'lang')),
    ):
        base = Path(os.environ.get(name, str(default)))
        names = [f'{tree}/{file}' for tree in trees for file in tree_files(base / tree)]
        fixture_hashes[name] = manifest_hash(base, names)
    inputs = {
        'repository': 'ArchonMegalon/chummer6-core', 'source_commit': commit,
        'source_tree': tree, 'sdk': sdk,
        'recipe_sha256': manifest_hash(seed, recipe), 'source_manifest_sha256': source_hash,
        'compiled_graph_sha256': manifest_hash(graph, tree_files(graph)),
        'fixture_manifest_sha256': digest(json.dumps(fixture_hashes, sort_keys=True,
                                                    separators=(',', ':')).encode()),
        'assembly_sha256': digest((seed / relative).read_bytes()),
        'adapter_sha256': digest((graph / 'MSTest.TestAdapter.dll').read_bytes()),
    }
    for key in ('assembly_sha256', 'adapter_sha256'):
        if inputs[key] != discovery[key]:
            raise ValueError(f"candidate {key} changed since discovery")
    if git('rev-parse', 'HEAD') != commit:
        raise ValueError("source commit changed while binding candidate inputs")
    validate_inputs(inputs)
    return inputs


def case_key(row):
    return row["fqn"], row["display"]


def validate_rows(rows):
    if any(not isinstance(row.get(key), str) or not row[key]
           for row in rows for key in ("id", "fqn", "display")):
        raise ValueError("missing test identity/name")
    if len({row["id"] for row in rows}) != len(rows):
        raise ValueError("duplicate test IDs")


def partition_platforms(selected):
    """Assign only six exact FQNs; preserve every original row, including DataRows."""
    validate_rows(selected)
    windows = [r for r in selected if r["fqn"] in WINDOWS_METHOD_ROWS]
    linux = [r for r in selected if r["fqn"] not in WINDOWS_METHOD_ROWS]
    if Counter(r["fqn"] for r in windows) != Counter(WINDOWS_METHOD_ROWS):
        raise ValueError("native Windows selection must contain exactly the required Windows rows")
    if len({case_key(r) for r in windows}) != len(windows):
        raise ValueError("ambiguous Windows FQN/DataRow display identity")
    if (Counter(r["id"] for r in linux + windows) != Counter(r["id"] for r in selected)
            or {case_key(r) for r in linux} & {case_key(r) for r in windows}):
        raise ValueError("platform selection is not exhaustive and disjoint")
    return linux, windows


def strict_json(raw):
    def pairs(items):
        result = {}
        for key, value in items:
            if key in result:
                raise ValueError("duplicate JSON key")
            result[key] = value
        return result
    return json.loads(raw, object_pairs_hook=pairs)


def require_hex(value, length, label):
    if not isinstance(value, str) or not re.fullmatch(r"[0-9a-f]{" + str(length) + "}", value):
        raise ValueError(f"invalid {label}")


def validate_inputs(inputs):
    if not isinstance(inputs, dict) or set(inputs) != INPUT_KEYS:
        raise ValueError("complete independently bound candidate inputs required")
    if inputs["repository"] != "ArchonMegalon/chummer6-core" or inputs["sdk"] != "10.0.103":
        raise ValueError("wrong Core repository or locked SDK")
    for key in INPUT_HASHES:
        require_hex(inputs[key], 64, key)
    for key in ("source_commit", "source_tree"):
        require_hex(inputs[key], 40, key)


def status_description(inputs, required):
    validate_inputs(inputs)
    local, windows = partition_platforms(required)
    if local:
        raise ValueError("native status must cover only the required Windows rows")
    # Commit labels change on identical-tree merges. Tree, recipe, complete
    # compiled graph, SDK, fixtures and row names must all remain identical.
    bound = {key: value for key, value in inputs.items() if key != "source_commit"}
    bound["rows"] = sorted(case_key(row) for row in windows)
    return "v1:" + digest(json.dumps(bound, sort_keys=True, separators=(',', ':')).encode())


def github_get(path):
    """Fixed-origin GET only; the workflow supplies a read-only GITHUB_TOKEN."""
    class NoRedirect(urllib.request.HTTPRedirectHandler):
        def redirect_request(self, *args, **kwargs):
            raise ValueError("GitHub API redirect refused")
    headers = {"Accept": "application/vnd.github+json", "X-GitHub-Api-Version": "2022-11-28"}
    if os.environ.get("GITHUB_TOKEN"):
        headers["Authorization"] = "Bearer " + os.environ["GITHUB_TOKEN"]
    request = urllib.request.Request("https://api.github.com/repos/" + REPOSITORY + path,
                                     headers=headers, method="GET")
    with urllib.request.build_opener(NoRedirect).open(request, timeout=30) as response:
        raw = response.read(2_000_001)
    if len(raw) > 2_000_000:
        raise ValueError("GitHub response exceeds bound")
    return strict_json(raw)


def owner_status(inputs, required, *, get=github_get, environ=None):
    description = status_description(inputs, required)
    env = os.environ if environ is None else environ
    sha, tree = inputs["source_commit"], inputs["source_tree"]
    if env.get("GITHUB_REPOSITORY") != REPOSITORY or env.get("GITHUB_SHA") != sha:
        raise ValueError("CI repository/checkout identity mismatch")
    commit = get("/git/commits/" + sha)
    if commit["sha"] != sha or commit["tree"]["sha"] != tree:
        raise ValueError("checkout tree differs from GitHub")
    pull_number = None
    if env.get("GITHUB_EVENT_NAME") == "pull_request":
        event = strict_json(Path(env["GITHUB_EVENT_PATH"]).read_bytes())
        pull_number = event["number"]
        if type(pull_number) is not int or pull_number <= 0:
            raise ValueError("invalid PR identity")
        pull = get(f"/pulls/{pull_number}")
        if (pull["state"] != "open" or pull["base"]["repo"]["full_name"] != REPOSITORY
                or pull["head"]["sha"] != event["pull_request"]["head"]["sha"]
                or sha not in {pull["head"]["sha"], pull["merge_commit_sha"]}):
            raise ValueError("PR head or synthetic merge is stale")
        subject = pull["head"]["sha"]
    elif env.get("GITHUB_EVENT_NAME") in {"push", "workflow_dispatch"}:
        # A completed merge can reuse its exact PR-head proof only if GitHub
        # identifies that merge and the complete checkout tree still matches.
        pulls = get(f"/commits/{sha}/pulls?per_page=100")
        if len(pulls) >= 100:
            raise ValueError("associated PR lookup is truncated")
        merged = [p for p in pulls if p.get("merge_commit_sha") == sha
                  and p.get("merged_at") and p["base"]["repo"]["full_name"] == REPOSITORY]
        if len(merged) > 1:
            raise ValueError("ambiguous merged PR")
        subject = merged[0]["head"]["sha"] if merged else sha
    else:
        raise ValueError("unsupported CI event")
    require_hex(subject, 40, "PR head")
    head = get("/git/commits/" + subject)
    if head["sha"] != subject or head["tree"]["sha"] != tree:
        raise ValueError("PR head tree diverges from tested checkout; requalify updated head")
    # GitHub returns newest first. Never search past a matching failure/spoof
    # for an older success. Missing/too-old-to-find evidence fails closed.
    for page in range(1, 11):
        statuses = get(f"/commits/{subject}/statuses?per_page=100&page={page}")
        latest = next((s for s in statuses if s["context"] == CONTEXT), None)
        if latest is not None:
            if ({key: latest["creator"].get(key) for key in OWNER} != OWNER
                    or latest["state"] != "success" or latest["description"] != description):
                raise ValueError("latest native status is not owner success for these exact inputs")
            if pull_number and get(f"/pulls/{pull_number}")["head"]["sha"] != subject:
                raise ValueError("PR head changed during status read")
            return {"status": "passed", "rows": len(required), "head": subject,
                    "tree": tree, "status_id": latest["id"], "binding": description}
        if len(statuses) < 100:
            break
    raise ValueError("missing authenticated owner native status")


def verify_linux_originals(selected, batches, completed, verify_trx):
    linux, windows = partition_platforms(selected)
    if Counter((r['id'], *case_key(r)) for batch in batches for r in batch) != Counter(
            (r['id'], *case_key(r)) for r in linux):
        raise ValueError("Linux batches are not the exact platform complement")
    indices = [r['batch'] for r in completed]
    if (any(type(i) is not int for i in indices) or len(indices) != len(set(indices))
            or set(indices) != set(range(len(batches)))):
        raise ValueError("missing, extra or duplicate completed Linux batch")
    for receipt in completed:
        rows = batches[receipt['batch']]
        raw = Path(receipt['trx']).read_bytes()
        if receipt['rows'] != len(rows) or receipt['sha256'] != digest(raw):
            raise ValueError("Linux TRX changed or row count differs")
        verify_trx(io.BytesIO(raw), rows)
    return linux, windows


def assess_coverage(selected, batches, completed, verify_trx, inputs):
    linux, windows = verify_linux_originals(selected, batches, completed, verify_trx)
    try:
        native = owner_status(inputs, windows)
    except (ValueError, KeyError, TypeError, OSError) as exc:
        native = {"status": "unverified", "rows": 0, "reason": str(exc)}
    return {"outcome": "Passed" if native['status'] == 'passed' else "Incomplete",
            "required_rows": len(selected), "linux_rows": len(linux), "windows": native}


def verify_originals(inputs, required, discovery, raw_trx, verify_trx):
    """Read-only validation of originals already in controller custody.

    This verifies actual row results, not the authority of their producer. The
    controller must additionally verify its original run/worktree/ordinary-NTFS
    and compiler/package receipts before authoring any status. No JSON approval
    or human-confirmation switch can turn these structural checks into authority.
    """
    for key in ("assembly_sha256", "adapter_sha256"):
        if discovery[key] != inputs[key]:
            raise ValueError("native discovery differs from measured candidate " + key)
    _, native = partition_platforms(discovery['cases'])
    if {case_key(r) for r in native} != {case_key(r) for r in required}:
        raise ValueError("native discovery FQN/DataRow identities differ")
    verify_trx(io.BytesIO(raw_trx), native)
    return {"original_rows_verified": len(native), "trx_sha256": digest(raw_trx),
            "context": CONTEXT, "description": status_description(inputs, required),
            "qualified": False, "authority": "controller must verify private original provenance"}


def main():
    sys.dont_write_bytecode = True
    parser = argparse.ArgumentParser(description="Read-only checks of prior approved Friday originals; never posts/qualifies.")
    parser.add_argument('--repo-root', type=Path, required=True)
    parser.add_argument('--assembly', type=Path, required=True)
    parser.add_argument('--plan', type=Path, required=True, help="independently measured Linux execution plan")
    parser.add_argument('--discovery', type=Path, required=True, help="original Friday adapter discovery")
    parser.add_argument('--trx', type=Path, required=True, help="original Friday TRX")
    args = parser.parse_args()
    spec = importlib.util.spec_from_file_location('shards', Path(__file__).with_name('run-source-regressions.py'))
    shards = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(shards)
    plan = strict_json(args.plan.read_bytes())
    discovery = strict_json(args.discovery.read_bytes())
    root = args.repo_root.resolve()
    inputs = bind_candidate_inputs(root, root, args.assembly.resolve().relative_to(root), discovery, shards.SDK)
    _, required = partition_platforms(plan['selected'])
    # The Linux job checks the exact graph it executed. Native builds can have
    # different PE/PDB bytes for the same reviewed Git tree. Validate the real
    # Windows assembly against its own discovery and TRX before attesting to
    # the independently measured Linux job's challenge.
    linux_inputs = plan['inputs']
    validate_inputs(linux_inputs)
    shared = ('repository', 'source_tree', 'sdk', 'fixture_manifest_sha256', 'adapter_sha256')
    if plan['plan_only'] or any(inputs[key] != linux_inputs[key] for key in shared):
        raise ValueError("Windows and Linux require the same reviewed source, SDK, fixtures and test adapter")
    report = verify_originals(inputs, required, discovery, args.trx.read_bytes(), shards.verify_trx)
    report['native_inputs'] = inputs
    report['description'] = status_description(linux_inputs, required)
    print(json.dumps(report, indent=2))


if __name__ == '__main__':
    main()
