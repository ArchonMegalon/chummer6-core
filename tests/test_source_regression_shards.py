"""Scheduler regressions. XML below is synthetic unit-test input, never CI evidence."""
from __future__ import annotations
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest import mock
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location('shards', ROOT / 'scripts/ai/run-source-regressions.py')
shards = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(shards)


def case(identity, fixture='ActualTests', method='Run', display=None):
    return {'id': str(identity), 'fqn': fixture + '.' + method,
            'display': display or method, 'file': '/old/source/Chummer.Tests/MisleadingTests.cs', 'line': 10}


def trx(rows):
    # Synthetic XML only exercises the parser, not product tests.
    tag = lambda name: '{' + shards.NS['t'] + '}' + name
    root = ET.Element(tag('TestRun'))
    definitions = ET.SubElement(root, tag('TestDefinitions'))
    results = ET.SubElement(root, tag('Results'))
    for i, row in enumerate(rows):
        definition = ET.SubElement(definitions, tag('UnitTest'), id=row['id'])
        cls, method = row['fqn'].rsplit('.', 1)
        ET.SubElement(definition, tag('TestMethod'), className=cls, name=method)
        ET.SubElement(results, tag('UnitTestResult'), testId=row['id'], executionId=f'execution-{i}',
                      outcome='Passed', testName=row['display'])
    summary = ET.SubElement(root, tag('ResultSummary'), outcome='Completed')
    ET.SubElement(summary, tag('Counters'), total=str(len(rows)), executed=str(len(rows)),
                  passed=str(len(rows)), failed='0', notExecuted='0')
    return ET.ElementTree(root)


class SourceShardTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.path = Path(self.temp.name)

    def test_union_retains_historical_substrings_and_actual_declarations(self):
        rows = [case('old', 'HistoricalTests', 'UnchangedPartial'),
                case('prefix', 'HistoricalTestsExtra'), case('data1', 'Sr6CreationFoundationTests', display='Run(1)'),
                case('data2', 'Sr6CreationFoundationTests', display='Run(2)'),
                case('dwarf', 'CharacterCreationDwarfPriorityTests'), case('other', 'UnrelatedTests')]
        manifest = {'cases': rows, 'fixtures': {
            'Chummer.Tests/Sr6CreationLifeModulesTests.cs': ['ChummerHelper', 'Sr6CreationFoundationTests'],
            'Chummer.Tests/T738DwarfPriorityTests.cs': ['CharacterCreationDwarfPriorityTests']}}
        selected, old = shards.select_cases(manifest, ['HistoricalTests', 'T738DwarfPriorityTests'])
        self.assertEqual({'old', 'prefix'}, old)
        self.assertEqual({'old', 'prefix', 'data1', 'data2', 'dwarf'}, {r['id'] for r in selected})

    def test_historical_standing_smoke_contract_is_preserved(self):
        paths, terms = shards.source_selection(ROOT)
        for name in ('CharacterFileServiceTests', 'CharacterCreationPrerequisiteServiceTests',
                     'CharacterCreationPrerequisiteDigestTests', 'CharacterCreationContactsServiceTests',
                     'CharacterCreationBootstrapServiceTests', 'FileSystemCharacterSourceDataResolverTests',
                     'CharacterCareerKarmaExpenseEditRulesTests', 'CharacterCareerNuyenExpenseEditRulesTests',
                     'CharacterCareerActiveSkillAdvanceRulesTests', 'CharacterCareerSkillGroupAdvanceRulesTests',
                     'CharacterCareerKnowledgeSkillAdvanceRulesTests', 'CharacterCreationFinalizationServiceTests',
                     'WorkspaceCharacterAfterRunRewardTests', 'CharacterAfterRunSettlementRulesTests',
                     'Sr6CoreProviderTests', 'Sr6CareerAttributeAdvancementTests'):
            self.assertIn(name, terms)
            self.assertIn(f'Chummer.Tests/{name}.cs', paths)

    def test_missing_fixture_or_duplicate_discovery_fails_closed(self):
        manifest = {'cases': [case(1)], 'fixtures': {'wrong.cs': ['AbsentTests']}}
        with self.assertRaisesRegex(ValueError, 'no discovered fixture'):
            shards.select_cases(manifest, ['ActualTests'])
        manifest['fixtures'] = {'right.cs': ['ActualTests']}
        manifest['cases'] *= 2
        with self.assertRaisesRegex(ValueError, 'duplicate'):
            shards.select_cases(manifest, ['ActualTests'])

    def test_partition_is_deterministic_disjoint_exhaustive_with_all_data_rows(self):
        rows = [case(f'{i}-{j}', method=f'Method{i:03}', display=f'Method{i:03}({j})')
                for i in range(100) for j in range(1 + i % 9)]
        batches = shards.partition(rows)
        self.assertEqual(batches, shards.partition(list(reversed(rows))))
        seen, methods = set(), set()
        for batch in batches:
            ids, fqns = {r['id'] for r in batch}, {r['fqn'] for r in batch}
            self.assertFalse(seen & ids)
            self.assertFalse(methods & fqns)
            self.assertLessEqual(len(fqns), 8)
            self.assertLessEqual(len(shards.test_filter(batch)), 8192)
            seen |= ids; methods |= fqns
        self.assertEqual({r['id'] for r in rows}, seen)

    def test_unsafe_filter_cannot_silently_change_selection(self):
        with self.assertRaisesRegex(ValueError, 'unsupported'):
            shards.partition([case('bad', method='Run|FullyQualifiedName~Other')])

    def verify(self, xml, expected):
        path = self.path / 'unit-fixture.trx'
        xml.write(path)
        return shards.verify_trx(path, expected)

    def test_every_data_row_identity_is_required_not_just_method_counts(self):
        rows = [case(1, display='Run(1)'), case(2, display='Run(2)')]
        self.assertEqual({'1', '2'}, self.verify(trx(rows), rows))
        corruptions = {
            'missing row': lambda r: r.find('t:Results', shards.NS).remove(r.find('t:Results/t:UnitTestResult', shards.NS)),
            'duplicate id new execution': lambda r: r.find('t:Results', shards.NS).append(ET.fromstring(
                '<UnitTestResult xmlns="' + shards.NS['t'] + '" testId="1" executionId="extra" outcome="Passed" testName="Run(1)"/>')),
            'wrong data id same counts': lambda r: r.find('t:Results/t:UnitTestResult', shards.NS).set('testId', 'wrong'),
            'wrong display': lambda r: r.find('t:Results/t:UnitTestResult', shards.NS).set('testName', 'Run(999)'),
            'failed row': lambda r: r.find('t:Results/t:UnitTestResult', shards.NS).set('outcome', 'Failed'),
            'skipped row': lambda r: r.find('t:Results/t:UnitTestResult', shards.NS).set('outcome', 'NotExecuted'),
            'duplicate execution': lambda r: r.findall('t:Results/t:UnitTestResult', shards.NS)[1].set('executionId', 'execution-0'),
            'missing definition': lambda r: r.find('t:TestDefinitions', shards.NS).remove(r.find('t:TestDefinitions/t:UnitTest', shards.NS)),
            'wrong method': lambda r: r.find('t:TestDefinitions/t:UnitTest/t:TestMethod', shards.NS).set('name', 'Other'),
            'bad counters': lambda r: r.find('t:ResultSummary/t:Counters', shards.NS).set('total', '1'),
            'aborted run': lambda r: r.find('t:ResultSummary', shards.NS).set('outcome', 'Aborted'),
        }
        for label, corrupt in corruptions.items():
            with self.subTest(label=label), self.assertRaises(ValueError):
                xml = trx(rows); corrupt(xml.getroot()); self.verify(xml, rows)
        rows[1]['display'] = rows[0]['display']
        self.assertEqual({'1', '2'}, self.verify(trx(rows), rows))
        with self.assertRaisesRegex(ValueError, 'duplicate'):
            self.verify(trx(rows), [rows[0], rows[0]])

    def test_process_homes_temp_and_working_data_are_private(self):
        one, two = self.path / 'one', self.path / 'two'
        one.mkdir(); two.mkdir()
        with mock.patch.dict(os.environ, {'CHUMMER_STATE_PATH': '/shared/state', 'NUGET_PACKAGES': '/locked/packages'}):
            first, second = shards.isolated_env(one), shards.isolated_env(two)
        for key in ('HOME', 'DOTNET_CLI_HOME', 'TMPDIR', 'APPDATA', 'LOCALAPPDATA', 'XDG_CONFIG_HOME'):
            self.assertNotEqual(first[key], second[key]); self.assertTrue(Path(first[key]).is_dir())
        self.assertNotIn('CHUMMER_STATE_PATH', first)
        self.assertEqual('/locked/packages', first['NUGET_PACKAGES'])
        seed = self.path / 'seed'; seed.mkdir()
        (seed / 'data.xml').write_text('real input')
        subprocess.run(['cp', '-a', '--reflink=auto', str(seed), str(one / 'work')], check=True)
        subprocess.run(['cp', '-a', '--reflink=auto', str(seed), str(two / 'work')], check=True)
        (one / 'work/data.xml').write_text('changed')
        self.assertEqual('real input', (two / 'work/data.xml').read_text())
        self.assertEqual('real input', (seed / 'data.xml').read_text())

    def run_stub(self, code, *, budget=3, batch_budget=3):
        seed = self.path / 'seed'; seed.mkdir()
        output = self.path / 'results'; output.mkdir()
        real_popen = subprocess.Popen
        def start(command, **kwargs):
            if command[0] == 'stub-dotnet':
                return real_popen([sys.executable, '-c', code], **kwargs)
            return real_popen(command, **kwargs)
        with mock.patch.object(shards.subprocess, 'Popen', side_effect=start):
            return shards.run_batches([[case(1)], [case(2, method='Second')]], output,
                                      'stub-dotnet', seed, Path('Tests.dll'), 1,
                                      budget=budget, batch_budget=batch_budget)

    def test_nonzero_process_exit_cannot_pass_or_start_later_batch(self):
        with self.assertRaisesRegex(RuntimeError, 'exit 9'):
            self.run_stub('raise SystemExit(9)')
        self.assertFalse((self.path / 'results/batch-0001').exists())
        self.assertFalse((self.path / 'results/summary.json').exists())
        self.assertEqual([], json.loads((self.path / 'results/progress.json').read_text())['completed'])

    def test_zero_exit_with_missing_trx_fails(self):
        with self.assertRaises(FileNotFoundError): self.run_stub('pass')

    def test_hard_timeout_stops_process_and_records_only_partial_progress(self):
        with self.assertRaisesRegex(TimeoutError, 'exceeded'):
            self.run_stub('import time; time.sleep(20)', batch_budget=0.1)
        self.assertFalse((self.path / 'results/summary.json').exists())
        self.assertFalse((self.path / 'results/batch-0001').exists())

    def test_service_deadline_is_independent_of_per_process_timeout(self):
        with self.assertRaisesRegex(TimeoutError, 'budget exhausted'):
            self.run_stub('import time; time.sleep(20)', budget=0.1)

    def test_successful_process_still_requires_exact_real_trx_validation(self):
        with mock.patch.object(shards, 'verify_trx', side_effect=ValueError('missing selected row')):
            with self.assertRaisesRegex(ValueError, 'missing selected row'): self.run_stub('pass')
        self.assertFalse((self.path / 'results/summary.json').exists())

    def test_declared_fixture_missing_despite_another_matching_class_fails(self):
        manifest = {'cases': [case(1)], 'fixtures': {'multiple.cs': ['ActualTests', 'MissingTests']},
                    'required_fixtures': ['ActualTests', 'MissingTests']}
        with self.assertRaisesRegex(ValueError, 'missing from discovery'):
            shards.select_cases(manifest, ['ActualTests'])

    def test_fixture_inputs_survive_but_capture_and_phase_outputs_are_private(self):
        env = {'CHUMMER_GRAPH352_REPLAY_PATH': '/frozen/352',
               'CHUMMER_UPGRADE1025_PACKET': '/frozen/1025',
               'CHUMMER_AMEND9967_FIXTURE': '/frozen/9967',
               'CHUMMER_V1_HISTORY540_CAPTURE': '/shared/capture',
               'CHUMMER_IDENTITY809_PHASE_PATH': '/shared/phases'}
        with mock.patch.dict(os.environ, env):
            actual = shards.isolated_env(self.path)
        for name in ('CHUMMER_GRAPH352_REPLAY_PATH', 'CHUMMER_UPGRADE1025_PACKET', 'CHUMMER_AMEND9967_FIXTURE'):
            self.assertEqual(env[name], actual[name])
        for name in ('CHUMMER_V1_HISTORY540_CAPTURE', 'CHUMMER_IDENTITY809_PHASE_PATH'):
            self.assertTrue(Path(actual[name]).is_relative_to(self.path))
            self.assertNotEqual(env[name], actual[name])
        source = (ROOT / 'Chummer.Tests/CharacterCreationEffectivePolicyTests.Upgrade1025.cs').read_text()
        self.assertIn('Path.Combine(Path.GetTempPath(), "chummer-upgrade1025-"', source)
        self.assertNotIn('Path.Combine(Packet1025, "runs"', source)

    def test_cancellation_stops_descendants_as_well_as_parent(self):
        import signal
        import time
        log = (self.path / 'child.log').open('w')
        pid_file = self.path / 'grandchild.pid'
        code = ("import subprocess,sys,time; from pathlib import Path; "
                "p=subprocess.Popen([sys.executable,'-c','import time; time.sleep(20)']); "
                f"Path({str(pid_file)!r}).write_text(str(p.pid)); time.sleep(20)")
        process = subprocess.Popen([sys.executable, '-c', code], start_new_session=True, stdout=log, stderr=log)
        active = {0: (process, log)}
        try:
            deadline = time.monotonic() + 3
            while not pid_file.exists() and time.monotonic() < deadline:
                time.sleep(0.01)
            self.assertTrue(pid_file.exists())
            grandchild = int(pid_file.read_text())
            shards.stop_children(active)
            self.assertIsNotNone(process.poll())
            stat = Path(f'/proc/{grandchild}/stat')
            deadline = time.monotonic() + 2
            while stat.exists() and stat.read_text().split()[2] != 'Z' and time.monotonic() < deadline:
                time.sleep(0.01)
            self.assertTrue(not stat.exists() or stat.read_text().split()[2] == 'Z')
        finally:
            shards.stop_children(active)

    def test_workflow_builds_once_on_same_runner_and_strictly_gates_downstream(self):
        workflow = (ROOT / '.github/workflows/package-plane.yml').read_text()
        source, rest = workflow.split('  source-regressions:\n', 1)[1].split('  no-siblings:\n', 1)
        step = source.split('      - name: Build and run affected authority tests\n', 1)[1].split('      - name:', 1)[0]
        self.assertEqual(1, step.count('dotnet build '))
        for token in ('--no-restore', 'timeout-minutes: 165', 'run-source-regressions.py'):
            self.assertIn(token, step)
        self.assertIn('timeout-minutes: 180', source)
        for token in ('--plan-only', '--sdk-version'): self.assertNotIn(token, step)
        for token in ('continue-on-error', 'strategy:'): self.assertNotIn(token, source)
        self.assertIn('Run Career Calendar authority tests', source)
        self.assertIn('"total": 108, "executed": 108, "passed": 108', source)
        self.assertIn('needs: source-regressions', rest)
        self.assertIn('if [[ "${SOURCE_REGRESSION_RESULT}" != "success" ]]', rest)
        self.assertLess(shards.BUDGET_SECONDS / 60, 165)
        self.assertLess(180, 360)


if __name__ == '__main__':
    unittest.main()
