"""Synthetic controls only: mock GitHub, fake graphs and generated TRX. No native evidence."""
import copy
import io
import json
import os
import runpy
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

from tests.test_source_regression_shards import shards, case, trx

platforms = shards.platforms


def native_rows():
    return [case(f'{i}-{j}', *fqn.rsplit('.', 1), display=f'{fqn} ({j})')
            for i, (fqn, count) in enumerate(platforms.WINDOWS_METHOD_ROWS.items()) for j in range(count)]


def xml(rows):
    stream = io.BytesIO()
    trx(rows).write(stream, encoding='utf-8')
    return stream.getvalue()


class RootAutomationTests(unittest.TestCase):
    def test_build_scripts_do_not_repair_source_or_load_shared_credentials(self):
        for path in Path(__file__).resolve().parents[1].glob("*.sh"):
            if path.is_symlink():
                self.fail(f"Root automation must not redirect to another checkout: {path.name}")
            script = path.read_text(encoding="utf-8")
            self.assertNotIn("/docker/EA/.env", script, path.name)
            self.assertNotRegex(script, r"(?i)stub out .*interfaces|\bgit\s+push\b", path.name)
            self.assertFalse("--yes" in script and "aider" in script.lower(), path.name)


class PlatformTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.path = Path(self.temp.name)
        self.windows, self.local = native_rows(), [case('linux')]
        self.inputs = {key: 'd' * 64 for key in platforms.INPUT_HASHES}
        self.inputs.update(repository=platforms.REPOSITORY, source_commit='a' * 40, source_tree='c' * 40, sdk='10.0.103')
        self.head = 'b' * 40
        self.pull = {'state': 'open', 'head': {'sha': self.head}, 'base': {'repo': {'full_name': platforms.REPOSITORY}},
                     'merge_commit_sha': self.inputs['source_commit']}
        self.event = self.path / 'event.json'
        self.event.write_text(json.dumps({'number': 185, 'pull_request': copy.deepcopy(self.pull)}))
        self.env = {'GITHUB_REPOSITORY': platforms.REPOSITORY, 'GITHUB_SHA': self.inputs['source_commit'],
                    'GITHUB_EVENT_NAME': 'pull_request', 'GITHUB_EVENT_PATH': str(self.event)}
        self.status = {'id': 42, 'creator': platforms.OWNER.copy(), 'context': platforms.CONTEXT, 'state': 'success',
                       'description': platforms.status_description(self.inputs, self.windows)}
        self.status_path = f'/commits/{self.head}/statuses?per_page=100&page=1'
        self.api = {'/pulls/185': self.pull, self.status_path: [self.status],
                    **{'/git/commits/' + sha: {'sha': sha, 'tree': {'sha': self.inputs['source_tree']}}
                       for sha in (self.head, self.inputs['source_commit'])}}

    def check(self):
        return platforms.owner_status(self.inputs, self.windows, get=self.api.__getitem__, environ=self.env)

    def test_synthetic_same_tree_merge_success_and_binding_changes(self):
        self.assertEqual('passed', self.check()['status'])
        for key in platforms.INPUT_HASHES | {'source_tree', 'sdk'}:
            changed = {**self.inputs, key: 'e' * len(self.inputs[key])}
            with self.subTest(key=key), self.assertRaises(ValueError):
                platforms.owner_status(changed, self.windows, get=self.api.__getitem__, environ=self.env)
        self.env['GITHUB_EVENT_NAME'] = 'push'
        self.api[f"/commits/{self.inputs['source_commit']}/pulls?per_page=100"] = [{**self.pull, 'merged_at': 'synthetic'}]
        self.assertEqual(self.head, self.check()['head'])

    def test_missing_pending_failed_spoofed_stale_and_revoked_statuses_fail(self):
        variants = [[], *[[{**self.status, 'state': state}] for state in ('pending', 'error', 'failure')],
                    [{**self.status, 'creator': {'login': 'ArchonMegalon', 'id': 99}}],
                    [{**self.status, 'creator': {'login': 'forged', 'id': 11421547}}],
                    [{**self.status, 'description': 'v1:' + '0' * 64}],
                    [{**self.status, 'context': 'unrelated'}],
                    [{**self.status, 'state': 'pending'}, self.status]]
        for statuses in variants:
            self.api[self.status_path] = statuses
            with self.subTest(statuses=statuses), self.assertRaises(ValueError):
                self.check()

    def test_wrong_tree_stale_head_checkout_and_repo_fail(self):
        self.api['/git/commits/' + self.head]['tree']['sha'] = 'f' * 40
        with self.assertRaisesRegex(ValueError, 'tree diverges'):
            self.check()
        self.api['/git/commits/' + self.head]['tree']['sha'] = self.inputs['source_tree']
        for mapping, key, wrong in ((self.pull['head'], 'sha', 'f' * 40),
                                    (self.pull, 'merge_commit_sha', 'f' * 40),
                                    (self.env, 'GITHUB_SHA', 'f' * 40),
                                    (self.env, 'GITHUB_REPOSITORY', 'fork/repo')):
            with mock.patch.dict(mapping, {key: wrong}), self.assertRaises(ValueError):
                self.check()
        original_get = self.api.__getitem__
        reads = []
        def moved_head(path):
            if path == '/pulls/185':
                reads.append(path)
                if len(reads) == 2:
                    return {**self.pull, 'head': {'sha': 'f' * 40}}
            return original_get(path)
        with self.assertRaisesRegex(ValueError, 'changed during'):
            platforms.owner_status(self.inputs, self.windows, get=moved_head, environ=self.env)

    def test_pagination_and_network_failure_are_fail_closed(self):
        self.api[self.status_path] = [{**self.status, 'context': 'other'}] * 100
        self.api[self.status_path.replace('&page=1', '&page=2')] = [self.status]
        self.assertEqual('passed', self.check()['status'])
        with mock.patch.object(platforms, 'owner_status', side_effect=OSError('synthetic offline')):
            coverage = platforms.assess_coverage(self.windows, [], [], shards.verify_trx, self.inputs)
        self.assertEqual('Incomplete', coverage['outcome'])

    def test_selection_and_original_failed_missing_or_changed_rows(self):
        self.assertEqual((self.local, self.windows), platforms.partition_platforms(self.local + self.windows))
        for wrong in (self.windows[:-1], self.windows + [self.windows[0]],
                      self.windows + [{**self.windows[0], 'id': 'extra', 'display': 'extra'}]):
            with self.assertRaises(ValueError):
                platforms.partition_platforms(wrong)
        native = [{**row, 'id': 'native-' + row['id']} for row in self.windows]
        discovery = {key: self.inputs[key] for key in ('assembly_sha256', 'adapter_sha256')}
        discovery['cases'] = native
        result = platforms.verify_originals(self.inputs, self.windows, discovery, xml(native), shards.verify_trx)
        self.assertEqual(len(self.windows), result['original_rows_verified'])
        self.assertFalse(result['qualified'])  # A synthetic fixture NEVER confers authority.
        for raw in (xml(native[:-1]), xml(native).replace(b'outcome="Passed"', b'outcome="Failed"', 1),
                    xml(native).replace(b'outcome="Passed"', b'outcome="NotExecuted"', 1),
                    xml(native).replace(f'total="{len(native)}"'.encode(), b'total="0"')):
            with self.assertRaises(ValueError):
                platforms.verify_originals(self.inputs, self.windows, discovery, raw, shards.verify_trx)
        discovery['assembly_sha256'] = 'f' * 64
        with self.assertRaises(ValueError):
            platforms.verify_originals(self.inputs, self.windows, discovery, xml(native), shards.verify_trx)

    def test_cli_completion_requires_linux_originals_and_live_owner(self):
        target = self.path / 'linux.trx'
        target.write_bytes(xml(self.local))
        completed = [{'batch': 0, 'trx': str(target), 'sha256': shards.sha(target), 'rows': 1}]
        plan = {'selected': self.local + self.windows, 'batches': [self.local], 'inputs': self.inputs,
                'assembly_sha256': self.inputs['assembly_sha256']}
        with mock.patch.object(platforms, 'owner_status', side_effect=ValueError('missing')):
            with self.assertRaisesRegex(ValueError, '10 native'):
                shards.finish_coverage(self.path, plan, completed)
        self.assertFalse((self.path / 'summary.json').exists())
        owner_result = self.check()
        with mock.patch.object(platforms, 'owner_status', return_value=owner_result):
            shards.finish_coverage(self.path, plan, completed)
            self.assertEqual(len(self.local) + len(self.windows), json.loads((self.path / 'summary.json').read_text())['rows'])
            for done in ([], completed * 2, [{**completed[0], 'rows': 99}]):
                with self.assertRaises(ValueError):
                    shards.finish_coverage(self.path, plan, done)
            target.write_bytes(xml(self.local).replace(b'outcome="Passed"', b'outcome="Failed"', 1))
            completed[0]['sha256'] = shards.sha(target)
            with self.assertRaises(ValueError):
                shards.finish_coverage(self.path, plan, completed)
        self.assertFalse((self.path / 'summary.json').exists())

    def test_api_is_fixed_origin_get_with_no_redirect_or_writes(self):
        response = mock.MagicMock()
        response.__enter__.return_value.read.return_value = b'[]'
        with mock.patch.dict(os.environ, {}, clear=True), mock.patch.object(platforms.urllib.request, 'build_opener') as build:
            build.return_value.open.return_value = response
            self.assertEqual([], platforms.github_get('/commits/' + self.head + '/statuses'))
            request = build.return_value.open.call_args.args[0]
            self.assertEqual('GET', request.get_method())
            self.assertTrue(request.full_url.startswith('https://api.github.com/repos/ArchonMegalon/chummer6-core/'))
            with self.assertRaises(ValueError):
                build.call_args.args[0]().redirect_request()

    def test_normal_cli_then_reconcile_preserves_linux_work(self):
        output = self.path / 'run'
        discovery = {key: self.inputs[key] for key in ('assembly_sha256', 'adapter_sha256')}
        selected = self.local + self.windows
        def run(batches, directory, *args):
            self.assertEqual(self.local, [r for batch in batches for r in batch])
            target = directory / 'linux.trx'
            target.write_bytes(xml(self.local))
            done = [{'batch': 0, 'trx': str(target), 'sha256': shards.sha(target), 'rows': 1}]
            shards.write_json(directory / 'progress.json', {'incomplete': False, 'completed': done})
            return done
        command = ['scheduler', '--repo-root', str(self.path), '--assembly', str(self.path / 'Tests.dll'),
                   '--output', str(output)]
        with (mock.patch.object(sys, 'argv', command),
              mock.patch.object(shards.shutil, 'which', return_value='/synthetic/dotnet'),
              mock.patch.object(shards, 'source_selection', return_value=([], [])),
              mock.patch.object(shards, 'discover', return_value=discovery),
              mock.patch.object(shards, 'select_cases', return_value=(selected, {'linux'})),
              mock.patch.object(shards, 'capacity', return_value={'workers': 1}),
              mock.patch.object(shards, 'checked', return_value=self.inputs['source_commit']),
              mock.patch.object(shards, 'snapshot', return_value=Path('Tests.dll')),
              mock.patch.object(platforms, 'bind_candidate_inputs', return_value=self.inputs),
              mock.patch.object(shards, 'run_batches', side_effect=run) as batches,
              mock.patch.object(platforms, 'owner_status', side_effect=ValueError('missing')) as status):
            with self.assertRaisesRegex(ValueError, '10 native'):
                shards.main()
            self.assertFalse((output / 'summary.json').exists())
            status.side_effect = None
            status.return_value = {'status': 'passed', 'rows': len(self.windows), 'status_id': 42}
            with mock.patch.object(sys, 'argv', command + ['--reconcile']):
                shards.main()
            batches.assert_called_once()
            self.assertEqual(len(self.local) + len(self.windows), json.loads((output / 'summary.json').read_text())['rows'])


class CandidateBindingTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.path = Path(self.temp.name)
        self.root, self.seed = self.path / 'repo', self.path / 'seed'
        self.root.mkdir()
        paths = ['scripts/ai/run-source-regressions.py', 'scripts/ai/source_regression_platforms.py',
                 'scripts/ai/DiscoverSourceTests.cs', '.github/workflows/package-plane.yml',
                 'Chummer.Application/packages.lock.json',
                 'Chummer.Tests/Fixture.cs', 'Chummer/data/fixture.xml', 'Chummer/lang/fixture.xml']
        paths += ['Chummer.Tests/TestData/AppliedAmend9967/' + tree + '/fixture.xml'
                  for tree in ('baseline/customdata', 'amended/customdata', 'initialize/data')]
        for name in paths:
            target = self.root / name
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(b'input fixture only\n')
        for command in (['init', '-q'], ['add', '.'],
                        ['-c', 'user.name=Unit Test', '-c', 'user.email=unit@example.invalid',
                         '-c', 'core.hooksPath=/dev/null', '-c', 'commit.gpgsign=false',
                         'commit', '-qm', 'Temporary input binding test']):
            subprocess.run(['git', *command], cwd=self.root, check=True, stdout=subprocess.DEVNULL)
        shutil.copytree(self.root, self.seed, ignore=shutil.ignore_patterns('.git'))
        self.relative = Path('Chummer.Tests/bin/Tests.dll')
        self.graph = (self.seed / self.relative).parent
        self.graph.mkdir(parents=True)
        for name in ('Tests.dll', 'MSTest.TestAdapter.dll', 'Product.dll', 'Tests.deps.json'):
            (self.graph / name).write_bytes(b'NOT AN ASSEMBLY: ' + name.encode())
        self.discovery = {'assembly_sha256': shards.sha(self.seed / self.relative),
                          'adapter_sha256': shards.sha(self.graph / 'MSTest.TestAdapter.dll')}
        env = mock.patch.dict(os.environ, {
            'CHUMMER_AMEND9967_FIXTURE': str(self.seed / 'Chummer.Tests/TestData/AppliedAmend9967'),
            'CHUMMER_AMEND9976_BASE_SOURCES': str(self.seed / 'Chummer')})
        env.start()
        self.addCleanup(env.stop)

    def bind(self):
        return platforms.bind_candidate_inputs(self.root, self.seed, self.relative, self.discovery, '10.0.103')

    def test_real_read_only_validator_cli_on_synthetic_originals(self):
        inputs = self.bind()
        shutil.copytree(self.graph, (self.root / self.relative).parent)
        rows = native_rows()
        plan, discovery, original = [self.path / name for name in ('plan.json', 'discovery.json', 'original.trx')]
        plan.write_text(json.dumps({'plan_only': False, 'selected': rows, 'inputs': inputs}))
        discovery.write_text(json.dumps({**self.discovery, 'cases': rows}))
        original.write_bytes(xml(rows))
        command = [sys.executable, platforms.__file__, '--repo-root', str(self.root),
                   '--assembly', str(self.root / self.relative), '--plan', str(plan),
                   '--discovery', str(discovery), '--trx', str(original)]
        before = {p.name: p.read_bytes() for p in (plan, discovery, original)}
        result = subprocess.run(command, capture_output=True, text=True, timeout=30)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertFalse(json.loads(result.stdout)['qualified'])
        self.assertEqual(before, {p.name: p.read_bytes() for p in (plan, discovery, original)})
        # The controller checks original native results while the GitHub status
        # binds the exact Linux graph, including a different compiler output.
        linux = {**inputs, 'compiled_graph_sha256': 'e' * 64, 'assembly_sha256': 'd' * 64}
        plan.write_text(json.dumps({'plan_only': False, 'selected': rows, 'inputs': linux}))
        result = subprocess.run(command, capture_output=True, text=True, timeout=30)
        self.assertEqual(0, result.returncode, result.stderr)
        verified = json.loads(result.stdout)
        self.assertEqual(inputs, verified['native_inputs'])
        self.assertEqual(platforms.status_description(linux, rows), verified['description'])
        plan.write_text(json.dumps({'plan_only': False, 'selected': rows,
                                    'inputs': {**linux, 'fixture_manifest_sha256': 'f' * 64}}))
        self.assertNotEqual(0, subprocess.run(command, capture_output=True, timeout=30).returncode)
        plan.write_bytes(before[plan.name])
        original.write_bytes(xml(rows).replace(b'outcome="Passed"', b'outcome="Failed"', 1))
        self.assertNotEqual(0, subprocess.run(command, capture_output=True, timeout=30).returncode)

    def test_graph_dependencies_and_source_recipe_and_fixtures_are_bound(self):
        first = self.bind()
        self.assertEqual(platforms.INPUT_KEYS, set(first))
        self.assertEqual(self.discovery['assembly_sha256'], first['assembly_sha256'])
        (self.graph / 'Product.dll').write_bytes(b'changed dependency, unchanged test DLL')
        second = self.bind()
        self.assertNotEqual(first['compiled_graph_sha256'], second['compiled_graph_sha256'])
        self.assertEqual(first['assembly_sha256'], second['assembly_sha256'])
        fixture = self.path / 'external-fixture'
        shutil.copytree(self.seed / 'Chummer.Tests/TestData/AppliedAmend9967', fixture)
        with mock.patch.dict(os.environ, {'CHUMMER_AMEND9967_FIXTURE': str(fixture)}):
            self.assertEqual(second['fixture_manifest_sha256'], self.bind()['fixture_manifest_sha256'])
            (fixture / 'baseline/customdata/fixture.xml').write_bytes(b'changed external input')
            self.assertNotEqual(second['fixture_manifest_sha256'], self.bind()['fixture_manifest_sha256'])

    def test_stale_discovery_and_dirty_source_cannot_claim_committed_source_binding(self):
        (self.graph / 'Tests.dll').write_bytes(b'replaced after discovery')
        with self.assertRaisesRegex(ValueError, 'changed since discovery'):
            self.bind()
        (self.root / 'Chummer.Tests/Fixture.cs').write_bytes(b'uncommitted edit')
        with self.assertRaisesRegex(ValueError, 'uncommitted tracked candidate inputs'):
            self.bind()

    def test_dirty_input_diagnostic_names_staged_modified_and_deleted_paths_only(self):
        modified = 'Chummer.Tests/Fixture.cs'
        lockfile = 'Chummer.Application/packages.lock.json'
        deleted = 'Chummer/data/fixture.xml'
        staged = 'Chummer.Tests/local "note"\n.cs'
        private_value = 'PRIVATE INPUT MUST NOT APPEAR IN THE DIAGNOSTIC'
        (self.root / modified).write_text(private_value)
        (self.root / lockfile).write_text(private_value)
        (self.root / deleted).unlink()
        (self.root / staged).write_text(private_value)
        subprocess.run(['git', 'add', '--', staged], cwd=self.root, check=True)
        with self.assertRaises(ValueError) as caught:
            self.bind()
        message = str(caught.exception)
        self.assertEqual({modified, lockfile, deleted, staged}, set(json.loads(message.split(': ', 1)[1])))
        self.assertNotIn(private_value, message)
        self.assertNotIn('\n', message)
        self.assertEqual(private_value, (self.root / modified).read_text())
        self.assertEqual(private_value, (self.root / lockfile).read_text())
        self.assertEqual(private_value, (self.root / staged).read_text())
        self.assertFalse((self.root / deleted).exists())

    def test_git_failure_is_not_relabelled_as_dirty_source(self):
        failure = subprocess.CalledProcessError(128, ['git', 'diff', '--quiet'])
        with mock.patch.object(platforms.subprocess, 'run', side_effect=failure):
            with self.assertRaises(subprocess.CalledProcessError) as caught:
                self.bind()
        self.assertIs(failure, caught.exception)

    def test_missing_source_and_linked_or_escaped_inputs_are_refused(self):
        (self.seed / 'Chummer.Tests/Fixture.cs').unlink()
        with self.assertRaisesRegex(ValueError, 'missing or linked'):
            self.bind()
        link = self.graph / 'Linked.dll'
        link.symlink_to(self.graph / 'Product.dll')
        with self.assertRaisesRegex(ValueError, 'linked'):
            platforms.tree_files(self.graph)
        with self.assertRaisesRegex(ValueError, 'unsafe'):
            platforms.manifest_hash(self.graph, ['../Product.dll'])



class HostedBundleTests(unittest.TestCase):
    """Tiny fake graphs and synthetic XML exercise transport, never product proof."""

    def setUp(self):
        CandidateBindingTests.setUp(self)
        self.relative = Path('Chummer.Tests/bin/Release/net10.0/Chummer.Tests.dll')
        graph = (self.seed / self.relative).parent
        old_graph = self.path / 'temporary-graph'
        shutil.move(str(self.graph), str(old_graph))
        graph.parent.mkdir(parents=True)
        shutil.move(str(old_graph), str(graph))
        self.graph = graph
        (graph / 'Tests.dll').rename(graph / 'Chummer.Tests.dll')
        self.discovery = {'assembly_sha256': shards.sha(self.seed / self.relative),
                          'adapter_sha256': shards.sha(graph / 'MSTest.TestAdapter.dll')}
        self.inputs = CandidateBindingTests.bind(self)
        self.env = {'GITHUB_RUN_ID': '123', 'GITHUB_RUN_ATTEMPT': '2',
                    'GITHUB_SHA': self.inputs['source_commit'], 'GITHUB_OUTPUT': str(self.path / 'outputs')}
        patcher = mock.patch.dict(os.environ, self.env)
        patcher.start()
        self.addCleanup(patcher.stop)
        # Two dependent hosts plus ordinary whole-method batches with DataRows.
        rows = [case('phase-' + str(i), *name.rsplit('.', 1))
                for i, name in enumerate(shards.RETAINED_PHASES)]
        rows += [case(f'policy-{i}-{j}', 'Chummer.Tests.CharacterCreationEffectivePolicyTests',
                      f'Method{i:03}', f'Method{i:03}({j})') for i in range(shards.HOSTED_SHARDS) for j in range(2)]
        rows += native_rows()
        self.old = sorted({row['fqn'].rsplit('.', 1)[0] for row in rows})
        self.discovery.update(cases=rows, fixtures={'Chummer.Tests/Fixture.cs': self.old})
        selected, previous = shards.select_cases(self.discovery, self.old)
        linux, windows = platforms.partition_platforms(selected)
        self.plan = {'source_commit': self.inputs['source_commit'], 'sdk': shards.SDK,
                     **{key: self.discovery[key] for key in ('assembly_sha256', 'adapter_sha256')},
                     'historical_rows': len(previous), 'union_rows': len(selected), 'added_rows': 0,
                     'historical_ids': sorted(previous), 'old_terms': self.old,
                     'batches': shards.partition(linux), 'selected': selected, 'linux_rows': len(linux),
                     'windows_required': windows, 'budget_seconds': shards.BUDGET_SECONDS,
                     'single_case_seconds': shards.SINGLE_CASE_SECONDS,
                     'batch_budget_seconds': shards.BATCH_SECONDS, 'plan_only': False, 'inputs': self.inputs}
        shards.write_json(self.path / 'source-files.json', ['Chummer.Tests/Fixture.cs'])
        shards.write_json(self.path / 'discovery.json', self.discovery)
        shards.prepare_hosted(self.plan, self.seed, self.relative, self.path)
        self.plan_hash = shards.sha(self.path / 'plan.json')
        self.results = self.path / 'results'
        self.results.mkdir()
        self.output = self.path / 'aggregate'
        self.output.mkdir()
        patcher = mock.patch.object(shards, 'source_selection', return_value=(['Chummer.Tests/Fixture.cs'], self.old))
        patcher.start()
        self.addCleanup(patcher.stop)

    def load(self, plan_hash=None):
        return shards.load_hosted_bundle(self.root, self.path, plan_hash or self.plan_hash)

    def receipts(self):
        for i, indices in enumerate(self.plan['hosted']['shards']):
            folder = self.results / f'core-linux-123-2-{i}'
            folder.mkdir()
            completed = []
            for local, index in enumerate(indices):
                path = folder / f'batch-{local:04d}' / 'results.trx'
                path.parent.mkdir()
                rows = self.plan['batches'][index]
                trx(rows).write(path)
                completed.append({'batch': index, 'rows': len(rows), 'sha256': shards.sha(path),
                                  'trx': path.relative_to(folder).as_posix()})
            shards.write_json(folder / 'shard.json', {'outcome': 'Passed', 'shard': i,
                'plan_sha256': self.plan_hash, 'inputs': self.inputs, 'run': self.plan['hosted']['run'],
                'workers': 1, 'completed': completed})

    def aggregate(self):
        shards.aggregate_hosted(self.plan, self.plan_hash, self.results, self.output)

    def test_prepare_load_and_relocate_exact_seed_without_build_or_discovery(self):
        self.assertFalse(self.seed.exists())
        self.assertFalse((self.path / 'windows-selection.json').exists())
        outputs = dict(line.split('=', 1) for line in (self.path / 'outputs').read_text().splitlines())
        self.assertEqual(self.plan_hash, outputs['plan-sha256'])
        self.assertEqual(list(range(shards.HOSTED_SHARDS)),
                         [row['shard'] for row in json.loads(outputs['matrix'])['include']])
        plan, seed, relative = self.load()
        self.assertEqual(self.plan, plan)
        self.assertEqual(self.inputs, platforms.bind_candidate_inputs(self.root, seed, relative, plan, shards.SDK))
        # Absolute discovery paths need not exist on a different hosted runner.
        relocated = self.path / 'relocated'
        relocated.mkdir()
        for name in ('plan.json', 'discovery.json', 'source-files.json', 'seed.tar.gz'):
            shutil.copy2(self.path / name, relocated / name)
        with mock.patch.dict(os.environ):
            os.environ.pop('CHUMMER_AMEND9967_FIXTURE', None)
            os.environ.pop('CHUMMER_AMEND9976_BASE_SOURCES', None)
            _, new_seed, _ = shards.load_hosted_bundle(self.root, relocated, self.plan_hash)
        self.assertEqual(shards.sha(seed / relative), shards.sha(new_seed / relative))

    def test_plan_source_run_and_selection_drift_fail_before_execution(self):
        original = (self.path / 'plan.json').read_bytes()
        changes = [lambda p: p.update(plan_only=True),
                   lambda p: p.update(source_commit='0' * 40),
                   lambda p: p.pop('single_case_seconds'),
                   lambda p: p['single_case_seconds'].clear(),
                   lambda p: p['hosted']['run'].update(GITHUB_RUN_ATTEMPT='1'),
                   lambda p: p['hosted'].update(workers=4),
                   lambda p: p['hosted']['shards'][0].pop(),
                   lambda p: p['batches'][0].clear(),
                   lambda p: p['selected'].pop(),
                   lambda p: p.update(linux_rows=p['linux_rows'] - 1),
                   lambda p: p['inputs'].update(compiled_graph_sha256='0' * 64)]
        for change in changes:
            with self.subTest(change=change), mock.patch.object(shards, 'run_batches') as run:
                plan = json.loads(original)
                change(plan)
                shards.write_json(self.path / 'plan.json', plan)
                with self.assertRaises(ValueError):
                    self.load(shards.sha(self.path / 'plan.json'))
                run.assert_not_called()
                if self.seed.exists():
                    shutil.rmtree(self.seed)
        (self.path / 'plan.json').write_bytes(original)
        with self.assertRaisesRegex(ValueError, 'plan hash'):
            self.load('0' * 64)
        (self.root / 'Chummer.Tests/Fixture.cs').write_text('changed source')
        with self.assertRaisesRegex(ValueError, 'uncommitted'):
            self.load()

    def test_changed_archive_or_compiled_graph_cannot_pass(self):
        original = (self.path / 'seed.tar.gz').read_bytes()
        (self.path / 'seed.tar.gz').write_bytes(original + b'changed')
        with self.assertRaisesRegex(ValueError, 'seed archive'):
            self.load()
        (self.path / 'seed.tar.gz').write_bytes(original)
        self.load()
        (self.seed / self.relative).write_bytes(b'changed compiled graph')
        shards.prepare_hosted(self.plan, self.seed, self.relative, self.path)
        with self.assertRaisesRegex(ValueError, 'changed since discovery'):
            self.load(shards.sha(self.path / 'plan.json'))

    def test_hosted_verifier_stages_only_the_checked_selection_result_and_receipt(self):
        script = Path(platforms.__file__).with_name('verify-hosted-ntfs.py')
        selection = self.path / 'windows-selection.json'
        original = self.path / 'native-windows.trx'
        output = self.path / 'verified-windows-tests'
        _, seed, relative = self.load()
        rows = self.plan['windows_required']
        shards.write_json(selection, {'inputs': self.inputs, 'cases': rows})
        (self.path / 'unrelated.log').write_text('private', encoding='utf-8')
        args = [str(script), str(selection), str(original), str((seed / relative).parent), '--results', str(output)]

        def verify():
            refs = [self.inputs['source_commit'], self.inputs['source_tree']]
            with mock.patch.object(sys, 'argv', args), mock.patch.object(sys, 'path', [str(script.parent), *sys.path]), \
                    mock.patch.object(subprocess, 'check_output', side_effect=refs):
                runpy.run_path(str(script), run_name='__main__')

        original.write_bytes(xml(rows[:-1]))
        with self.assertRaises(ValueError):
            verify()
        self.assertFalse(output.exists())
        original.write_bytes(xml(rows))
        verify()
        self.assertEqual({'native-windows.trx', 'windows-selection.json', 'verification.json'},
                         {item.name for item in output.iterdir()})
        for item in (selection, original):
            self.assertEqual(item.read_bytes(), (output / item.name).read_bytes())
        result = json.loads((output / 'verification.json').read_bytes())
        self.assertEqual(len(rows), result['original_rows_verified'])
        self.assertEqual(shards.sha(original), result['trx_sha256'])
        self.assertEqual(shards.sha(selection), result['selection_sha256'])
        self.assertEqual(self.inputs['source_commit'], result['source_commit'])
        self.assertEqual(self.inputs['source_tree'], result['source_tree'])
        self.assertEqual(self.inputs['compiled_graph_sha256'], result['compiled_graph_sha256'])
        self.assertFalse(result['qualified'])
        with self.assertRaises(FileExistsError):
            verify()

    def test_exact_originals_gate_windows_handoff(self):
        self.receipts()
        self.aggregate()
        handoff = json.loads((self.output / 'windows-selection.json').read_text())
        self.assertEqual(self.inputs, handoff['inputs'])
        self.assertEqual(self.plan['windows_required'], handoff['cases'])
        summary = json.loads((self.output / 'linux-summary.json').read_text())
        self.assertEqual(self.plan['linux_rows'], summary['linux_rows'])
        self.assertEqual(10, summary['windows_rows_pending'])
        # Even after a prior good aggregate, missing evidence removes the handoff.
        shutil.rmtree(self.results / 'core-linux-123-2-1')
        with self.assertRaisesRegex(ValueError, 'missing or unexpected'):
            self.aggregate()
        self.assertFalse((self.output / 'windows-selection.json').exists())

    def test_duplicate_missing_foreign_failed_or_misassigned_shards_fail_closed(self):
        self.receipts()
        path = self.results / 'core-linux-123-2-0/shard.json'
        original = path.read_bytes()
        changes = [lambda r: r.update(shard=1), lambda r: r.update(outcome='Incomplete'),
                   lambda r: r.update(plan_sha256='0' * 64),
                   lambda r: r['inputs'].update(source_commit='0' * 40),
                   lambda r: r['run'].update(GITHUB_RUN_ATTEMPT='1'),
                   lambda r: r['completed'].append(r['completed'][0]),
                   lambda r: r['completed'].pop(),
                   lambda r: r['completed'][0].update(batch=999),
                   lambda r: r['completed'][0].update(trx='../other/results.trx'),
                   lambda r: r['completed'][0].update(rows=999),
                   lambda r: r['completed'][0].update(sha256='0' * 64)]
        for change in changes:
            with self.subTest(change=change):
                receipt = json.loads(original)
                change(receipt)
                shards.write_json(path, receipt)
                with self.assertRaises(ValueError):
                    self.aggregate()
                self.assertFalse((self.output / 'windows-selection.json').exists())
        path.write_bytes(original)
        (self.results / 'unexpected-shard').mkdir()
        with self.assertRaisesRegex(ValueError, 'unexpected'):
            self.aggregate()

    def test_rehashed_failing_missing_duplicate_or_renamed_original_rows_fail(self):
        self.receipts()
        folder = self.results / 'core-linux-123-2-0'
        receipt = json.loads((folder / 'shard.json').read_text())
        path = folder / receipt['completed'][0]['trx']
        original = path.read_bytes()
        changes = [lambda tree: tree.find('t:Results/t:UnitTestResult', shards.NS).set('outcome', 'Failed'),
                   lambda tree: tree.find('t:Results/t:UnitTestResult', shards.NS).set('testName', 'other'),
                   lambda tree: tree.find('t:Results', shards.NS).clear(),
                   lambda tree: tree.find('t:Results', shards.NS).append(
                       copy.deepcopy(tree.find('t:Results/t:UnitTestResult', shards.NS)))]
        import xml.etree.ElementTree as ET
        for change in changes:
            with self.subTest(change=change):
                tree = ET.ElementTree(ET.fromstring(original))
                change(tree)
                tree.write(path)
                receipt['completed'][0]['sha256'] = shards.sha(path)
                shards.write_json(folder / 'shard.json', receipt)
                with self.assertRaises(ValueError):
                    self.aggregate()
                self.assertFalse((self.output / 'windows-selection.json').exists())

    def test_each_runner_uses_one_host_and_binds_success_after_execution(self):
        plan, seed, relative = self.load()
        folder = self.path / 'execute'
        folder.mkdir()
        def execute(batches, output, *args, **kwargs):
            self.assertEqual(1, kwargs['workers'])
            completed = []
            for local, rows in enumerate(batches):
                path = output / f'batch-{local:04d}/results.trx'
                path.parent.mkdir()
                trx(rows).write(path)
                completed.append({'batch': local, 'trx': str(path), 'rows': len(rows), 'sha256': shards.sha(path)})
            return completed
        with mock.patch.object(shards.shutil, 'which', return_value='/stub/dotnet'), \
             mock.patch.object(shards, 'checked', return_value=shards.SDK), \
             mock.patch.object(shards, 'capacity', return_value={'workers': 4}), \
             mock.patch.object(shards, 'run_batches', side_effect=execute):
            shards.run_hosted_shard(self.root, plan, self.plan_hash, seed, relative, 0, folder)
        receipt = json.loads((folder / 'shard.json').read_text())
        self.assertEqual(plan['hosted']['shards'][0], [r['batch'] for r in receipt['completed']])
        self.assertEqual(self.plan_hash, receipt['plan_sha256'])
        self.assertTrue(all(not Path(r['trx']).is_absolute() for r in receipt['completed']))

    def test_failed_shard_never_emits_a_success_receipt(self):
        plan, seed, relative = self.load()
        folder = self.path / 'failed-execute'
        folder.mkdir()
        with mock.patch.object(shards.shutil, 'which', return_value='/stub/dotnet'), \
             mock.patch.object(shards, 'checked', return_value=shards.SDK), \
             mock.patch.object(shards, 'capacity', return_value={'workers': 4}), \
             mock.patch.object(shards, 'run_batches', side_effect=TimeoutError('synthetic timeout')):
            with self.assertRaisesRegex(TimeoutError, 'synthetic'):
                shards.run_hosted_shard(self.root, plan, self.plan_hash, seed, relative, 0, folder)
        self.assertFalse((folder / 'shard.json').exists())

    def test_large_plan_preserves_all_required_rows_and_705_batches(self):
        # Synthetic scale model, explicitly not rediscovery of the product DLL.
        rows = [case('phase-' + str(i), *name.rsplit('.', 1))
                for i, name in enumerate(shards.RETAINED_PHASES)]
        rows += [case(f'{i}-{j}', 'Chummer.Tests.CharacterCreationEffectivePolicyTests',
                      f'Synthetic{i:03}', f'Synthetic{i:03}({j})')
                 for i in range(703) for j in range(7 if i < 74 else 6)]
        self.assertEqual(4304, len(rows + native_rows()))
        batches = shards.partition(rows)
        self.assertEqual(705, len(batches))
        assignments = shards.hosted_partition(batches)
        self.assertEqual(shards.HOSTED_SHARDS, len(assignments))
        self.assertEqual(assignments, shards.hosted_partition(shards.partition(list(reversed(rows)))))
        self.assertCountEqual(range(705), [i for group in assignments for i in group])
        self.assertLessEqual(max(map(len, assignments)) - min(map(len, assignments)), 1)
        phases = shards.retained_dependencies(batches)
        self.assertTrue(any(all(i in group for i in phases) for group in assignments))
        self.assertCountEqual(rows, [r for group in assignments for i in group for r in batches[i]])
        with self.assertRaisesRegex(ValueError, 'empty'):
            shards.hosted_partition([])


class HostedPartitionTests(unittest.TestCase):
    def test_equipment_opening_scenarios_get_exact_independent_filters(self):
        fixture = "Chummer.Tests.CharacterCreationEffectivePolicyTests"
        method = "Play_equipment_opening_revalidates_current_sources_and_ends_after_one_request"
        rows = [case(scenario, fixture, method, display=f'{method} ("{scenario}")')
                for scenario in ("cancel", "source", "equipment", "refused")]
        batches = shards.partition(rows)
        self.assertCountEqual([[row] for row in rows], batches)
        for group in batches:
            row, = group
            expected = rf'(FullyQualifiedName={fixture}.{method}&Name={method} \("{row["id"]}"\))'
            self.assertEqual(expected, shards.test_filter(group))

    def test_unknown_timings_preserve_exact_existing_placement(self):
        width = shards.HOSTED_SHARDS
        batches = [[case(str(i), 'Synthetic.Fixture', f'Method{i}')] for i in range(width + 2)]
        batches[0] = [case('phase2', *shards.RETAINED_PHASES[1].rsplit('.', 1))]
        batches[width + 1] = [case('phase1', *shards.RETAINED_PHASES[0].rsplit('.', 1))]
        expected = [[width + 1, 0], [1, width], *[[i] for i in range(2, width)]]
        for timings in ({}, {'Unselected.Fixture.Method': 1000.0}):
            with self.subTest(timings=timings), mock.patch.object(shards, 'HOSTED_METHOD_SECONDS', timings):
                self.assertEqual(expected, shards.hosted_partition(batches))

    def test_clustered_expensive_rows_balance_without_changing_originals(self):
        width = shards.HOSTED_SHARDS
        fixture = 'Chummer.Tests.CharacterCreationEffectivePolicyTests'
        method = 'LeasedProjection_Reserve_late_fault_after_flush_cannot_publish_or_commit'
        expensive = fixture + '.' + method
        self.assertIn(expensive, shards.ROW_ISOLATED_METHODS)
        # Cluster expensive cases in the same early positions each round so
        # naive round-robin assignment would put several on the same host.
        cluster = (width + 3) // 4
        heavy = [i for i in range(4 * width) if i % width < cluster][:width]
        unknown = [i for i in range(4 * width) if i not in heavy]
        batches = [[case(str(i), fixture, method if i in heavy else f'Synthetic{i}', f'row({i})')]
                   for i in range(4 * width)]
        original = copy.deepcopy(batches)
        expected = [sorted([heavy[i], *unknown[i::width]]) for i in range(width)]
        with mock.patch.object(shards, 'HOSTED_METHOD_SECONDS', {expensive: 100.0}):
            assignments = shards.hosted_partition(batches)
            self.assertEqual(expected, assignments)
            self.assertEqual(assignments, shards.hosted_partition(copy.deepcopy(batches)))
        self.assertEqual(original, batches)
        self.assertEqual(width, len(assignments))
        self.assertEqual([4] * width, list(map(len, assignments)))
        self.assertCountEqual(range(4 * width), [i for group in assignments for i in group])
        self.assertCountEqual([row for batch in original for row in batch],
                              [row for group in assignments for i in group for row in batches[i]])
        loads = [sum(100 if batches[i][0]['fqn'] == expensive else 1 for i in group)
                 for group in assignments]
        self.assertEqual([103] * width, loads)
        self.assertEqual([3] * width, [sum(i in unknown for i in group) for group in assignments])

    def test_costs_count_distinct_methods_and_each_isolated_row_batch(self):
        width = shards.HOSTED_SHARDS
        batches = [[case(str(i), 'Synthetic.Fixture', f'Method{i}')] for i in range(2 * width)]
        batches[0] = [case(f'a-{i}', 'Synthetic.Fixture', 'A') for i in range(10)]
        batches[1] = [case('b', 'Synthetic.Fixture', 'B'), case('c', 'Synthetic.Fixture', 'C')]
        batches[2] = [case('d', 'Synthetic.Fixture', 'D'),
                      *[case(f'e-{i}', 'Synthetic.Fixture', 'E') for i in range(2)]]
        isolated = sorted(shards.ROW_ISOLATED_METHODS)[0]
        for i in (4, 5):
            batches[i] = [case(f'isolated-{i}', *isolated.rsplit('.', 1), display=f'row({i})')]
        batches[6] = [case(f'unknown-{i}', 'Synthetic.Fixture', name)
                      for i, name in enumerate(('UnknownA', 'UnknownA', 'UnknownB'))]
        timings = {'Synthetic.Fixture.A': 100.0, 'Synthetic.Fixture.B': 60.0,
                   'Synthetic.Fixture.C': 50.0, 'Synthetic.Fixture.D': 108.0,
                   'Synthetic.Fixture.Method3': 109.5, isolated: 100.5}
        last = 2 * width - 1
        expected = [[1, last], [3, last - 1], [2, last - 2], [4, last - 4],
                    [5, last - 3], [0, last - 5], [6, last - 6],
                    *[[i, i + width - 7] for i in range(7, width)]]
        with mock.patch.object(shards, 'HOSTED_METHOD_SECONDS', timings):
            self.assertEqual(expected, shards.hosted_partition(batches))

    def test_dependency_group_fits_even_when_cheapest_and_keeps_phase_order(self):
        width = shards.HOSTED_SHARDS
        for count in sorted({2, 3, 16, 17, 18, 31, 32, 33, 65, width, width + 1, width + 2,
                             2 * width - 1, 2 * width, 2 * width + 1, 4 * width + 1}):
            batches = [[case(str(i), 'Synthetic.Fixture', f'Method{i}')] for i in range(count)]
            batches[0] = [case('phase2', *shards.RETAINED_PHASES[1].rsplit('.', 1))]
            batches[-1] = [case('phase1', *shards.RETAINED_PHASES[0].rsplit('.', 1))]
            for phase_seconds in (0.1, 60.0):
                timings = {batch[0]['fqn']: 100.0 for batch in batches}
                timings.update({name: phase_seconds for name in shards.RETAINED_PHASES})
                with self.subTest(count=count, phase_seconds=phase_seconds), \
                        mock.patch.object(shards, 'HOSTED_METHOD_SECONDS', timings):
                    assignments = shards.hosted_partition(batches)
                    self.assertEqual(assignments, shards.hosted_partition(batches))
                    self.assertEqual(min(width, count - 1), len(assignments))
                    self.assertCountEqual(range(count), [i for group in assignments for i in group])
                    self.assertLessEqual(max(map(len, assignments)) - min(map(len, assignments)), 1)
                    host = next(group for group in assignments if count - 1 in group)
                    self.assertEqual([count - 1, 0], host[:2])
                    if phase_seconds == 60.0:
                        # The pair's combined cost exceeds a single 100-second batch.
                        self.assertIs(host, assignments[0])
                    for group in assignments:
                        singles = [i for i in group if i not in (0, count - 1)]
                        self.assertEqual(sorted(singles), singles)


if __name__ == '__main__':
    unittest.main()
