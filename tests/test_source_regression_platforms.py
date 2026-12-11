"""Synthetic controls only: mock GitHub, fake graphs and generated TRX. No native evidence."""
import copy
import io
import json
import os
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
        self.assertEqual(9, result['original_rows_verified'])
        self.assertFalse(result['qualified'])  # A synthetic fixture NEVER confers authority.
        for raw in (xml(native[:-1]), xml(native).replace(b'outcome="Passed"', b'outcome="Failed"', 1),
                    xml(native).replace(b'outcome="Passed"', b'outcome="NotExecuted"', 1),
                    xml(native).replace(b'total="9"', b'total="8"')):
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
            with self.assertRaisesRegex(ValueError, 'nine native'):
                shards.finish_coverage(self.path, plan, completed)
        self.assertFalse((self.path / 'summary.json').exists())
        owner_result = self.check()
        with mock.patch.object(platforms, 'owner_status', return_value=owner_result):
            shards.finish_coverage(self.path, plan, completed)
            self.assertEqual(10, json.loads((self.path / 'summary.json').read_text())['rows'])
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
            with self.assertRaisesRegex(ValueError, 'nine native'):
                shards.main()
            self.assertFalse((output / 'summary.json').exists())
            status.side_effect = None
            status.return_value = {'status': 'passed', 'rows': 9, 'status_id': 42}
            with mock.patch.object(sys, 'argv', command + ['--reconcile']):
                shards.main()
            batches.assert_called_once()
            self.assertEqual(10, json.loads((output / 'summary.json').read_text())['rows'])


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


if __name__ == '__main__':
    unittest.main()
