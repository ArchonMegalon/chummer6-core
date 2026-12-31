"""Scheduler regressions. XML below is synthetic unit-test input, never CI evidence."""
from __future__ import annotations
import importlib.util
import json
import os
from pathlib import Path
import re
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


def retained_cases():
    return [case(f'phase-{index}', *name.rsplit('.', 1))
            for index, name in enumerate(shards.RETAINED_PHASES, 1)]


def synthetic_retained_host():
    """Subprocess fixture for scheduler unit tests; its XML is never product evidence."""
    import signal
    import time
    folder, mode = Path(sys.argv[1]), sys.argv[2]
    rows = json.loads((folder / 'expected.json').read_text())
    variable = shards.RETAINED_FIXTURE_VARIABLE
    root = Path(os.environ[variable]) if variable in os.environ else None
    event = {'ids': [r['id'] for r in rows], 'pid': os.getpid(),
             'root': str(root) if root else None}
    with (folder.parent / 'synthetic-host-events.jsonl').open('a') as log:
        log.write(json.dumps(event) + '\n')
    if rows[0]['fqn'] == shards.RETAINED_PHASES[0]:
        assert root.is_absolute() and not root.exists()
        assert root.parent.stat().st_mode & 0o777 == 0o700
        root.mkdir()
        (root / 'pid').write_text(str(os.getpid()))
        if mode == 'parallel':
            deadline = time.monotonic() + 3
            while not (folder.parent / 'ordinary-started').exists():
                assert time.monotonic() < deadline, 'unrelated batches must run in parallel'
                time.sleep(0.01)
        if mode == 'cancel':
            os.kill(os.getppid(), signal.SIGTERM)
            time.sleep(20)
        if mode == 'timeout':
            time.sleep(20)
        if mode == 'phase1-fail':
            raise SystemExit(7)
        if mode == 'missing-trx':
            return
        (root / 'published').write_text('unit-test transport')
    elif rows[0]['fqn'] == shards.RETAINED_PHASES[1]:
        assert (root / 'published').exists()
        previous = int((root / 'pid').read_text())
        assert previous != os.getpid() and not Path(f'/proc/{previous}').exists()
        if mode == 'phase2-fail':
            raise SystemExit(8)
    else:
        assert root is None
        (folder.parent / 'ordinary-started').touch()
    xml = trx(rows)
    if mode == 'corrupt-trx' and rows[0]['fqn'] == shards.RETAINED_PHASES[0]:
        xml.getroot().find('t:Results/t:UnitTestResult', shards.NS).set('testId', 'wrong')
    xml.write(folder / 'results.trx')


class RetainedSourceSchedulerTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.path = Path(self.temp.name)

    def test_partition_keeps_all_rows_once_and_separates_only_real_phase_pair(self):
        rows = retained_cases() + [case(1), case(2, display='Run(2)'), case(3, 'OtherTests')]
        batches = shards.partition(rows)
        self.assertEqual(batches, shards.partition(list(reversed(rows))))
        self.assertEqual([[rows[0]], [rows[1]], sorted(rows[2:], key=lambda r: (r['fqn'], r['id']))], batches)
        self.assertEqual([0, 1], shards.retained_dependencies(batches))
        self.assertCountEqual([r['id'] for r in rows], [r['id'] for b in batches for r in b])

    def test_missing_phase_or_mixed_batch_fails_before_any_process_or_fixture(self):
        first, second = retained_cases()
        for rows in ([first], [second]):
            with self.assertRaisesRegex(ValueError, 'both phase'):
                shards.partition(rows)
        invalid = ([[second]], [[first]], [[first, case('ordinary')], [second]],
                   [[first], [second], [second]])
        for batches in invalid:
            with self.subTest(batches=batches), mock.patch.object(shards.subprocess, 'Popen') as start:
                with self.assertRaisesRegex(ValueError, 'retained-source'):
                    shards.run_batches(batches, self.path, 'stub-dotnet', self.path,
                                       Path('Tests.dll'), 2)
                start.assert_not_called()
        self.assertFalse((self.path / 'retained-sources').exists())

    def run_pair(self, mode, *, budget=10, batch_budget=10):
        seed = self.path / 'seed'; seed.mkdir(exist_ok=True)
        output = self.path / mode; output.mkdir()
        rows = retained_cases() + ([case('ordinary')] if mode == 'parallel' else [])
        real_popen = subprocess.Popen
        def start(command, **kwargs):
            if command[0] != 'stub-dotnet':
                return real_popen(command, **kwargs)
            folder = next(arg.split(':', 1)[1] for arg in command if arg.startswith('--ResultsDirectory:'))
            code = f"import runpy; runpy.run_path({str(Path(__file__).resolve())!r})['synthetic_retained_host']()"
            return real_popen([sys.executable, '-c', code, folder, mode], **kwargs)
        with mock.patch.object(shards.subprocess, 'Popen', side_effect=start):
            return shards.run_batches(shards.partition(rows), output, 'stub-dotnet', seed,
                                      Path('Tests.dll'), 2, budget=budget, batch_budget=batch_budget)

    def test_existing_fixture_is_never_reused_or_removed(self):
        root = self.path / 'retained-sources/fixture'; root.mkdir(parents=True)
        marker = root / 'published'; marker.write_text('preserve failed attempt')
        with mock.patch.object(shards.subprocess, 'Popen') as start:
            with self.assertRaises(FileExistsError):
                shards.run_batches(shards.partition(retained_cases()), self.path,
                                   'stub-dotnet', self.path, Path('Tests.dll'), 2)
            start.assert_not_called()
        self.assertEqual('preserve failed attempt', marker.read_text())

    def test_ordered_fresh_processes_share_private_root_and_ordinary_work_stays_parallel(self):
        inherited = self.path / 'operator-fixture'; inherited.mkdir()
        with mock.patch.dict(os.environ, {shards.RETAINED_FIXTURE_VARIABLE: str(inherited)}):
            completed = self.run_pair('parallel')
        output = self.path / 'parallel'
        events = [json.loads(line) for line in (output / 'synthetic-host-events.jsonl').read_text().splitlines()]
        self.assertCountEqual(['phase-1', 'phase-2', 'ordinary'], [r for e in events for r in e['ids']])
        first, second = [next(e for e in events if e['ids'] == [f'phase-{n}']) for n in (1, 2)]
        self.assertNotEqual(first['pid'], second['pid'])
        self.assertEqual(first['root'], second['root'])
        self.assertNotEqual(str(inherited), first['root'])
        self.assertTrue(inherited.is_dir())
        self.assertFalse((output / 'retained-sources').exists())
        self.assertEqual(3, len(completed))
        for result in completed:
            path = Path(result['trx'])
            self.assertEqual(result['sha256'], shards.sha(path))
            shards.verify_trx(path, json.loads((path.parent / 'expected.json').read_text()))
        self.assertEqual('completed', json.loads((output / 'progress.json').read_text())['status'])

    def test_phase_failure_or_unverified_trx_preserves_fixture_without_replay(self):
        for mode, error in [('phase1-fail', RuntimeError), ('phase2-fail', RuntimeError),
                            ('missing-trx', FileNotFoundError), ('corrupt-trx', ValueError)]:
            with self.subTest(mode=mode), self.assertRaises(error):
                self.run_pair(mode)
            output = self.path / mode
            events = [json.loads(line) for line in (output / 'synthetic-host-events.jsonl').read_text().splitlines()]
            self.assertEqual(2 if mode == 'phase2-fail' else 1, len(events))
            self.assertTrue((output / 'retained-sources/fixture/pid').exists())
            self.assertEqual('incomplete', json.loads((output / 'progress.json').read_text())['status'])
            self.assertFalse((output / 'summary.json').exists())

    def test_cancellation_and_deadline_stop_phase1_without_starting_phase2(self):
        for mode, options, error in [('cancel', {}, InterruptedError),
                                     ('timeout', {'budget': 1}, TimeoutError)]:
            with self.subTest(mode=mode), self.assertRaises(error):
                self.run_pair(mode, **options)
            output = self.path / mode
            events = [json.loads(line) for line in (output / 'synthetic-host-events.jsonl').read_text().splitlines()]
            self.assertEqual(1, len(events))
            self.assertFalse(Path(f"/proc/{events[0]['pid']}").exists())
            self.assertTrue((output / 'retained-sources/fixture').is_dir())
            self.assertFalse((output / 'batch-0001').exists())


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

    def test_recovery_methods_keep_all_rows_in_independent_sessions(self):
        fixture = 'Chummer.Tests.InitialEdgeTests'
        rows = [case(f'{method}-{i}', fixture, method, f'{method} ({i})')
                for method in ('Terminal_postimage_refuses_metadata_until_journal_and_archive_acknowledge',
                               'Recovery_archive_protected_bytes_carry_the_real_lifecycle_through_terminal_ack')
                for i in range(4)]
        fixture = 'Chummer.Tests.CharacterSr5NaturalRecoveryTransactionTests'
        rows += [case(f'{method}-{i}', fixture, method, f'{method} ({i})')
                 for method in ('Calendar_edit_is_refused_before_mutation_and_recovery_can_cancel_after_reopen',
                                'Native_recovery_observation_keeps_public_rereads_and_saved_owner_fences')
                 for i in range(2)]
        batches = shards.partition(rows + [case('ordinary')])
        self.assertEqual(5, len(batches))
        self.assertEqual(batches, shards.partition([case('ordinary')] + list(reversed(rows))))
        self.assertCountEqual(rows + [case('ordinary')], [row for group in batches for row in group])
        self.assertEqual([1, 2, 2, 4, 4], sorted(map(len, batches)))
        for batch in batches:
            self.assertEqual(1, len({row['fqn'] for row in batch}))

    def test_completion_methods_run_separately_with_every_original_row(self):
        fixture = 'Chummer.Tests.CharacterCreationCompletionApplyTests'
        rows = [case(f'{m}-{i}', fixture, m, f'{m} ({i})')
                for m in ('Completion_apply_native_atomic_faults_preserve_or_recover_one_exact_commit',
                          'Composite89_stage_atomic_fault_preserves_history_and_exact_replay')
                for i in range(4)]
        batches = shards.partition(rows)
        self.assertEqual(2, len(batches))
        self.assertEqual(batches, shards.partition(list(reversed(rows))))
        self.assertCountEqual(rows, [row for batch in batches for row in batch])
        for batch in batches:
            self.assertEqual(1, len({row['fqn'] for row in batch}))

    def test_slow_policy_rows_run_with_their_original_ids_and_exact_names(self):
        fixture = 'Chummer.Tests.CharacterCreationEffectivePolicyTests'
        method = 'Campaign528_malformed_committed_identity_returns_corrupt_read_without_breaking_List'
        campaign = [case(f'{member}-{missing}', fixture, method, f'{method} ("{member}",{missing})')
                    for member in ('Binding', 'RetainedIdentity') for missing in ('True', 'False')]
        method = 'ReceiptHistory4975_completed_display_mutation_retires_observation_after_restoration'
        receipt = [case(f'receipt-{i}', fixture, method, f'{method} ("display-{i}")')
                   for i in range(9)]
        method = 'LeasedProjection_Reserve_late_fault_after_flush_cannot_publish_or_commit'
        reserve = [case(f'reserve-{fault}', fixture, method, f'{method} ("{fault}")')
                   for fault in ('cancellation', 'retained-source', 'final-revalidation')]
        method = 'Wizard_cancellation_while_queued_does_not_publish'
        queued = [case(f'queued-{operation}', fixture, method, f'{method} ("{operation}")')
                  for operation in ('preview', 'attributes', 'skills')]
        method = 'ConditionReadReuse_lends_bounded_history_only_within_one_read_and_rejects_exact_byte_drift'
        loans = [case(f'loan-{mutable}-{current}', fixture, method, f'{method} ({mutable},{current})')
                 for mutable in ('True', 'False') for current in ('True', 'False')]
        method = 'ConditionReadReuse_claimed_write_lends_history_but_rechecks_sources_after_flush'
        writes = [case(f'write-{fault}', fixture, method, f'{method} ("{fault}")')
                  for fault in ('none', 'current', 'history', 'cancellation')]
        method = 'ConditionTransferLoan_commit_rejects_equal_metadata_archive_drift_after_flush'
        transfers = [case(f'transfer-{current}', fixture, method, f'{method} ({current})')
                     for current in ('True', 'False')]
        method = 'ConditionTransferLoan_claim_keeps_both_fresh_final_evaluations_after_callbacks'
        evaluations = [case(f'evaluation-{index}', fixture, method, f'{method} ({index})')
                       for index in (2, 3)]
        method = 'ConditionTransferLoan_returning_final_after_callback_cannot_publish_changed_authority'
        callbacks = [case(f'callback-{fault}', fixture, method, f'{method} ("{fault}")')
                     for fault in ('owner', 'record', 'proposed-record', 'current-source', 'historical-source')]
        method = 'ConditionTransferLoan_late_callbacks_cannot_publish_mutated_storage'
        storage = [case(f'storage-{hook}-{fault}', fixture, method, f'{method} ("{hook}","{fault}")')
                   for hook, fault in (
                       *((hook, fault) for fault in ('record', 'current-source', 'historical-source')
                         for hook in ('capture', 'stamp')),
                       *((hook, 'staged-bytes') for hook in ('flush', 'evaluation', 'capture', 'stamp')),
                       *(('stamp', 'staged-' + suffix) for suffix in ('length', 'time', 'mode', 'link')))]
        method = 'VerifiedArchive4807_verified_review_rechecks_changes_after_temp_flush_without_commit_or_replay'
        archive = [case(f'archive-{change}-{direct}', fixture, method, f'{method} ("{change}",{direct})')
                   for direct in (False, True)
                   for change in ('revoked-apply', 'campaign-transition', 'source', 'cancellation')
                   if direct or change != 'cancellation']
        method = 'Initial_native_completion_refuses_changed_inputs_before_semantic_borrow'
        changed_inputs = [case(f'borrow-{ordered}-{change}', fixture, method, f'{method} ({ordered},"{change}")')
                          for ordered in (False, True)
                          for change in ('source', 'receipt', 'authority', 'campaign', 'owner')]
        method = 'LocalCaptureProjection_initial_Play_read_reuses_completion_replays_independently_and_refuses_source_tamper'
        initial_play = [case(f'play-{ordered}', fixture, method, f'{method} ({ordered})')
                        for ordered in (False, True)]
        method = 'RiggerTransportDrone_native_resources_A_mundane_starter_equipment_completes_applies_and_reopens'
        rigger = [case(f'rigger-{drone}', fixture, method, f'{method} ({drone})') for drone in (False, True)]
        method = 'LeasedProjection_canceled_previews_and_late_write_faults_cannot_publish_or_reuse_calculation'
        previews = [case(f'preview-{fault}', fixture, method, f'{method} ("{fault}")')
                    for fault in ('retained-source', 'cancellation')]
        method = 'LeasedProjection_late_retained_source_drift_refuses_result_and_next_operation_replays'
        late_drift = [case(f'drift-{phase}', fixture, method, f'{method} ("{phase}")')
                      for phase in ('preview', 'recovery-read')]
        method = 'LocalCaptureStoreProjection_same_store_confirm_reuses_until_publication_and_reopens_independently'
        store = [case(f'store-{value}', fixture, method, f'{method} ({value})') for value in (False, True)]
        method = 'MutableQueries4846_immutable_and_injected_parsers_commit_once_and_revalidate_archive'
        parsers = [case(f'parser-{value}', fixture, method, f'{method} ({value})') for value in (False, True)]
        method = 'CompletionReadback5035_post_rename_tamper_cannot_acknowledge_from_memory_or_replay'
        rename = [case(f'rename-{source}-{value}', fixture, method, f'{method} ("{source}",{value})')
                  for source in ('runner', 'retained') for value in (False, True)]
        method = 'Play_equipment_lends_only_one_calculation_to_a_fresh_preview_read'
        equipment = [case(f'equipment-{scenario}', fixture, method, f'{method} ("{scenario}")')
                     for scenario in ('preview', 'continued-preview', 'source-drift', 'display-cancel',
                                      'display-drift', 'display-retire', 'other-store', 'disposed')]
        for cases in (equipment, previews, late_drift, store, parsers, rename,
                      campaign, receipt, reserve, queued, loans, writes, transfers, evaluations,
                      callbacks, storage, archive, changed_inputs, initial_play, rigger):
            with self.subTest(method=cases[0]['fqn']):
                batches = shards.partition(cases)
                self.assertEqual([[r] for r in sorted(cases, key=lambda row: row['id'])], batches)
                self.assertEqual(batches, shards.partition(list(reversed(cases))))
                for row, in batches:
                    escaped = row['display'].replace('(', r'\(').replace(')', r'\)')
                    self.assertEqual(f"(FullyQualifiedName={row['fqn']}&Name={escaped})", shards.test_filter([row]))
                    self.assertEqual({row['id']}, self.verify(trx([row]), [row]))
                    with self.assertRaises(ValueError):
                        self.verify(trx([{**row, 'display': row['display'] + ' changed'}]), [row])
                with self.assertRaises(ValueError):
                    self.verify(trx([cases[0]]), [cases[1]])
                with self.assertRaisesRegex(ValueError, 'ambiguous DataRow'):
                    shards.partition([cases[0], {**cases[1], 'display': cases[0]['display'].swapcase()}])

    def test_unsafe_filter_cannot_silently_change_selection(self):
        with self.assertRaisesRegex(ValueError, 'unsupported'):
            shards.partition([case('bad', method='Run|FullyQualifiedName~Other')])

    def test_slow_policy_pack_retains_every_row_and_isolates_timed_out_drift_cases(self):
        # Source reconstruction of timed-out run 48365289309, batch 65.
        # IDs below are synthetic unit inputs, never candidate execution proof.
        fixture = 'Chummer.Tests.CharacterCreationEffectivePolicyTests'
        methods = {
            'Attributes774_full_draft_reprices_requested_attribute_preserves_origins_and_cold_retry': 2,
            'Attributes774_later_ordinary_skills_receipt_retains_exact_attribute_origin_and_current_projection': 1,
            'Attributes774_lower_logic_with_retained_point_purchases_reports_exact_budget_blocker_without_write': 1,
            'Attributes774_manual_replacement_preserves_exact_choices_and_replays_cold': 4,
            'Attributes774_stale_authority_does_not_write': 9,
            'Attributes774_unknown_duplicate_targets_and_bare_serialized_intent_do_not_authorize_replacement': 1,
            'Campaign512_actual_execution_covers_both_rows_and_reconstructs_cold': 2,
            'Campaign512_actual_store_precommit_revalidates_and_cold_read_uses_committed_history': 2,
        }
        rows = [case(f'{name}-{i}', fixture, name, f'{name}({i})')
                for name, count in methods.items() for i in range(count)]
        self.assertEqual(22, len(rows))
        batches = shards.partition(rows)
        drift_method = fixture + '.Attributes774_stale_authority_does_not_write'
        drift_batches = [batch for batch in batches if batch[0]['fqn'] == drift_method]
        self.assertEqual(9, len(drift_batches))
        self.assertEqual(batches, shards.partition(list(reversed(rows))))
        self.assertCountEqual(rows, [row for batch in batches for row in batch])
        for batch in drift_batches:
            self.assertEqual(1, len(batch))
            row = batch[0]
            self.assertIn('FullyQualifiedName=' + drift_method + '&Name=', shards.test_filter(batch))
            self.assertEqual({row['id']}, self.verify(trx(batch), batch))
        other = [batch for batch in batches if batch[0]['fqn'] != drift_method]
        self.assertEqual([4, 2, 2, 2, 1, 1, 1], [len(batch) for batch in other])
        for batch in other:
            self.assertEqual(1, len({row['fqn'] for row in batch}))
            self.assertEqual('FullyQualifiedName=' + batch[0]['fqn'], shards.test_filter(batch))

    def test_manual_attribute_replacements_have_independent_exact_batches(self):
        # Run 48475816866, batch 50 exhausted 2700s on the original four-row FQN.
        # The existing fixture isolation must now schedule four distinct methods.
        prefix = 'Attributes774_manual_replacement_preserves_exact_choices_and_replays_cold'
        source = (ROOT / 'Chummer.Tests/CharacterCreationEffectivePolicyTests.AttributesReplacement774.cs').read_text()
        scenarios = re.findall(
            r'\[TestMethod\]\s+public void (' + re.escape(prefix) + r'_\w+)\(\)\s*'
            r'=> AssertManualAttributesReplacement774\("([^"]+)"\);', source)
        expected = [(prefix + '_' + operation.replace('-', '_'), operation)
                    for operation in ('reduction', 'point-exchange', 'reallocation', 'retained-zero')]
        self.assertCountEqual(expected, scenarios)
        self.assertCountEqual([name for name, _ in expected], re.findall(
            r'\bpublic void (' + re.escape(prefix) + r'\w*)\(', source))
        fixture = 'Chummer.Tests.CharacterCreationEffectivePolicyTests'
        manual = [case('manual-' + operation, fixture, name) for name, operation in scenarios]
        neighbor = [case('neighbor-' + str(i), fixture, 'OtherPolicy', f'OtherPolicy({i})')
                    for i in range(2)]
        phases = retained_cases()
        rows = manual + neighbor + phases + [case('ordinary')]
        batches = shards.partition(rows)
        self.assertEqual(batches, shards.partition(list(reversed(rows))))
        self.assertCountEqual(rows, [row for batch in batches for row in batch])
        self.assertEqual([0, 1], shards.retained_dependencies(batches))
        self.assertIn(neighbor, batches)
        for row in manual:
            with self.subTest(method=row['fqn']):
                batch = next(batch for batch in batches if row in batch)
                self.assertEqual([row], batch)
                self.assertEqual('FullyQualifiedName=' + row['fqn'], shards.test_filter(batch))
                self.assertEqual({row['id']}, self.verify(trx(batch), batch))
                with self.assertRaises(ValueError):
                    self.verify(trx(neighbor), batch)

    def test_private_draft_observations_have_independent_exact_batches(self):
        # Run 48491585627, batch 72 exhausted 2700s on four Priority DataRows.
        # SumToTen's two rows call the same helper later in the selection.
        # Preserve the six original (books, linked, buildMethod) combinations.
        source = (ROOT / 'Chummer.Tests/CharacterCreationEffectivePolicyTests.Sources839.Private.cs').read_text()
        priority = 'Sources839_V3_private_Draft_observation_transfer_preserves_capture_identity'
        sum_to_ten = 'Composite897_SumToTen_private_Draft_observation_preserves_capture_identity'
        names = '(?:' + priority + '|' + sum_to_ten + ')'
        scenarios = re.findall(
            r'\[TestMethod\]\s+public void (' + names + r'_\w+)\(\)\s*'
            r'=> AssertPrivateDraftObservation897\((true|false), (true|false), '
            r'CharacterCreationBuildMethods\.(Priority|SumToTen)\);', source)
        expected = [
            (priority + '_local_without_selection', 'false', 'false', 'Priority'),
            (priority + '_local_with_selection', 'true', 'false', 'Priority'),
            (priority + '_linked_without_selection', 'false', 'true', 'Priority'),
            (priority + '_linked_with_selection', 'true', 'true', 'Priority'),
            (sum_to_ten + '_without_selection', 'false', 'false', 'SumToTen'),
            (sum_to_ten + '_with_selection', 'true', 'false', 'SumToTen'),
        ]
        self.assertCountEqual(expected, scenarios)
        self.assertCountEqual([row[0] for row in expected], re.findall(
            r'\bpublic void (' + names + r'\w*)\(', source))
        fixture = 'Chummer.Tests.CharacterCreationEffectivePolicyTests'
        observations = [case(name, fixture, name) for name, *_ in scenarios]
        neighbor = [case('neighbor-' + str(i), fixture,
                         'Sources839_V3_attribute_rebase_keeps_schema_books_and_exact_cold_history',
                         f'Rebase({i})') for i in range(2)]
        rows = observations + neighbor + retained_cases() + [case('ordinary')]
        native = [case(f'native-{name}-{i}', *name.rsplit('.', 1), display=f'{name}({i})')
                  for name, count in shards.platforms.WINDOWS_METHOD_ROWS.items() for i in range(count)]
        linux, windows = shards.platforms.partition_platforms(rows + native)
        self.assertCountEqual(native, windows)
        self.assertCountEqual(rows, linux)
        batches = shards.partition(linux)
        self.assertEqual(batches, shards.partition(list(reversed(linux))))
        self.assertCountEqual(rows, [row for batch in batches for row in batch])
        self.assertEqual([0, 1], shards.retained_dependencies(batches))
        self.assertIn(neighbor, batches)
        for row in observations:
            with self.subTest(method=row['fqn']):
                batch = next(batch for batch in batches if row in batch)
                self.assertEqual([row], batch)
                self.assertEqual('FullyQualifiedName=' + row['fqn'], shards.test_filter(batch))
                self.assertEqual({row['id']}, self.verify(trx(batch), batch))
                with self.assertRaises(ValueError):
                    self.verify(trx(observations), batch)

    def test_slow_methods_start_early_without_merging_retained_phases_or_large_datarows(self):
        fixture = 'Chummer.Tests.CharacterCreationEffectivePolicyTests'
        large = [case(f'large-{i}', fixture, 'Large', f'Large({i})') for i in range(38)]
        small = [case('small', fixture, 'Small')]
        ordinary = [case('ordinary', 'AlphabeticallyEarlierTests')]
        phases = retained_cases()
        batches = shards.partition(ordinary + small + large + phases)
        self.assertEqual([0, 1], shards.retained_dependencies(batches))
        self.assertCountEqual(large, batches[2])
        self.assertEqual(small, batches[3])
        self.assertEqual(ordinary, batches[4])
        self.assertCountEqual(ordinary + small + large + phases,
                              [row for batch in batches for row in batch])
        with self.assertRaisesRegex(ValueError, 'bounded filter'):
            shards.partition([case('too-long', fixture, 'x' * 8192)])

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

    def test_saved_troll_first_play_stays_whole_and_both_first_play_cases_have_placement_costs(self):
        fixture = "Chummer.Tests.CharacterCreationEffectivePolicyTests"
        saved = case(1, fixture, "ReviewedAmmo4731_native_Troll_saved_metadata_edit_before_first_Play_preserves_historical_completion_and_Origin")
        original = case(2, fixture, "ReviewedAmmo4731_native_Troll_first_Play_preserves_reviewed_load_and_reopens_the_same_Origin")
        batches = shards.partition([saved, original])
        self.assertCountEqual([[saved], [original]], batches)
        self.assertEqual(75 * 60, shards.session_budget([saved]))
        self.assertEqual(45 * 60, shards.session_budget([original]))
        self.assertEqual(45 * 60, shards.session_budget([saved, original]))
        self.assertEqual(0.1, shards.session_budget([saved], override=0.1))
        self.assertEqual(3600, shards.HOSTED_METHOD_SECONDS[saved["fqn"]])
        self.assertEqual(2340, shards.HOSTED_METHOD_SECONDS[original["fqn"]])
        self.assertEqual(330 * 60, shards.BUDGET_SECONDS)
        self.assertCountEqual([[0], [1]], shards.hosted_partition(batches))

    def test_committed_retry_has_more_time_only_as_a_single_original_case(self):
        fixture = "Chummer.Tests.CharacterCreationEffectivePolicyTests"
        method = "Initiative925_committed_v4_complete_retry_requires_genuine_complete_and_reconciles_before_refusal"
        retry = case(1, fixture, method)
        other = case(2, fixture, method + "_other")
        self.assertEqual([[retry]], shards.partition([retry]))
        self.assertEqual(75 * 60, shards.session_budget([retry]))
        self.assertEqual(45 * 60, shards.session_budget([other]))
        self.assertEqual(45 * 60, shards.session_budget([retry, other]))
        self.assertEqual(0.1, shards.session_budget([retry], override=0.1))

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

    def test_workflow_builds_once_shards_original_batches_and_strictly_gates_downstream(self):
        workflow = (ROOT / '.github/workflows/package-plane.yml').read_text()
        prepare, rest = workflow.split('  prepare-source-regressions:\n', 1)[1].split('  linux-source-shards:\n', 1)
        execute, rest = rest.split('  source-regressions:\n', 1)
        aggregate, consumer = rest.split('  no-siblings:\n', 1)
        step = prepare.split('      - name: Build and prepare affected authority tests\n', 1)[1].split('      - name:', 1)[0]
        self.assertEqual(1, workflow.count('dotnet build Chummer.Tests/Chummer.Tests.csproj'))
        for token in ('--no-restore', '--prepare-hosted', 'run-source-regressions.py'):
            self.assertIn(token, step)
        for token in ('--plan-only', '--sdk-version', '--hosted-windows'):
            self.assertNotIn(token, workflow)
        for token in ('continue-on-error', 'dotnet build ', 'dotnet restore ', '--prepare-hosted'):
            self.assertNotIn(token, execute + aggregate)
        for token in (f'max-parallel: {shards.HOSTED_SHARDS}', 'fail-fast: false', '--run-shard', 'timeout-minutes: 340',
                      'needs: prepare-source-regressions', 'needs.prepare-source-regressions.outputs.plan-sha256',
                      'artifact-ids: ${{ needs.prepare-source-regressions.outputs.bundle-artifact-id }}',
                      'core-linux-${{ github.run_id }}-${{ github.run_attempt }}-${{ matrix.shard }}',
                      'if: always()', '/batch-*/results.trx', '/batch-*/vstest.log', 'if-no-files-found: error'):
            self.assertIn(token, execute)
        for token in ('needs: [prepare-source-regressions, linux-source-shards]', 'if: always() &&',
                      '--aggregate-hosted', '--shard-results', 'merge-multiple: false',
                      '[[ "${PREPARE_RESULT}" == "success" && "${SHARD_RESULT}" == "success" ]]'):
            self.assertIn(token, aggregate)
        self.assertIn('Run Career Calendar authority tests', prepare)
        self.assertIn('"total": 108, "executed": 108, "passed": 108', prepare)
        self.assertIn("if: github.event_name != 'pull_request' || github.event.pull_request.number != 185", prepare)
        self.assertIn('needs: [source-regressions, windows-source-regressions]', consumer)
        self.assertIn('if [[ "${SOURCE_REGRESSION_RESULT}" != "success" || "${WINDOWS_REGRESSION_RESULT}" != "success" ]]', consumer)
        self.assertEqual(330 * 60, shards.BUDGET_SECONDS)
        self.assertEqual(45 * 60, shards.BATCH_SECONDS)
        self.assertEqual(22, shards.HOSTED_SHARDS)
        self.assertIn('timeout-minutes: 355', execute)
        self.assertIn('timeout-minutes: 75', prepare)
        self.assertIn('timeout-minutes: 30', aggregate)

    def test_linux_sdk_fetch_retries_incomplete_downloads_before_strict_verification(self):
        workflow = (ROOT / '.github/workflows/package-plane.yml').read_text()
        installs = workflow.split('- name: Install the digest-locked .NET SDK archive')[1:]
        self.assertEqual(3, len(installs))
        for install in installs:
            step = install.split('- name:', 1)[0]
            self.assertIn("--proto '=https'", step)
            self.assertIn('--retry 4 --retry-all-errors --retry-delay 3 --retry-max-time 360', step)
            self.assertIn('--connect-timeout 20 --max-time 180 --remove-on-error', step)
            self.assertLess(step.index('--retry-all-errors'), step.index('--output "${core_dotnet_archive}"'))
            self.assertLess(step.index('--output "${core_dotnet_archive}"'), step.index('sha512sum --check --strict'))
            self.assertLess(step.index('sha512sum --check --strict'), step.index('--extract-sdk-archive'))

    def test_final_source_gate_rejects_all_unsuccessful_upstream_states(self):
        import textwrap
        workflow = (ROOT / '.github/workflows/package-plane.yml').read_text()
        gate = workflow.split('      - name: Require preparation and every Linux shard to succeed\n', 1)[1]
        script = textwrap.dedent(gate.split('        run: |\n', 1)[1].split('      - name:', 1)[0])
        states = ('success', 'failure', 'cancelled', 'skipped', '', 'unknown')
        for prepare in states:
            for shard in states:
                with self.subTest(prepare=prepare, shard=shard):
                    result = subprocess.run(['bash', '--noprofile', '--norc', '-c', script],
                        env={'PATH': os.defpath, 'PREPARE_RESULT': prepare, 'SHARD_RESULT': shard},
                        capture_output=True, timeout=5)
                    self.assertEqual(prepare == shard == 'success', result.returncode == 0)


if __name__ == '__main__':
    unittest.main()
