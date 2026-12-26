import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from trade_order_review import compare_series


class TradeOrderTests(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.roots = [Path(temp.name) / name for name in ('aba', 'bab')]
        for root in self.roots:
            for position, name in enumerate(root.name):
                self.frame(root / str(position), name)

    def frame(self, folder, state, held=False, player='test'):
        folder.mkdir(parents=True, exist_ok=True)
        candidate = dict(candidate_id='single', quantity=1, available=not held)
        option = dict(option_id='economy.ship_items', event_candidates=[candidate],
                      availability_notes=['teacher_development_stock_retained;test'] if held else [])
        result = dict(availability=dict(state_hash=state, options=[option]),
                      goal_resolution=dict(source_state_hash=state, status='resolved',
                                           bound_candidate_ids=[] if held else ['single']))
        self.save(folder, 'before', dict(state_hash=state, save_id=dict(status='available', value='farm'),
                                         player_id=dict(status='available', value=player)))
        self.save(folder, '02-rank-options.request', dict(state_hash=state, dataset_path=str(folder / 'unused')))
        self.save(folder, '02-rank-options', result)

    @staticmethod
    def save(folder, name, record):
        (folder / (name + '.json')).write_text(json.dumps(record), encoding='utf-8')

    def test_distinct_orders_match(self):
        self.assertEqual(compare_series(self.roots),
                         dict(inputs=2, requests=6, changed_inputs_by_field={}))

    def set_replay_options(self, **options):
        for root in self.roots:
            for frame in root.iterdir():
                state = json.loads((frame / 'before.json').read_bytes())['state_hash']
                request = dict(state_hash=state, dataset_path=str(frame / 'unused'))
                request.update(options)
                self.save(frame, '02-rank-options.request', request)

    def test_explicit_default_and_null_are_baseline(self):
        for student in (None, 'default'):
            with self.subTest(student=student):
                self.set_replay_options(experimental_student_id=student)
                self.assertEqual(compare_series(self.roots)['changed_inputs_by_field'], {})

    def test_identical_nonbaseline_options_in_every_series_are_rejected(self):
        for options in (
            dict(experimental_student_id='example'),
            dict(experimental_student_id=''),
            dict(EXPERIMENTAL_STUDENT_ID='example'),
            dict(experimental_student_id='default', EXPERIMENTAL_STUDENT_ID='example'),
            dict(training_report={}),
            dict(training_report={'schema_version': 'baseline_training_report.v1'}),
            dict(dataset_path=None),
            dict(dataset_path='  '),
            dict(require_structured_policy=True),
            dict(policy_checkpoint_path='example'),
        ):
            with self.subTest(options=options):
                self.set_replay_options(**options)
                with self.assertRaisesRegex(ValueError, 'only empty baseline'):
                    compare_series(self.roots)

    def test_only_middle_request_loses_surplus(self):
        self.frame(self.roots[0] / '1', 'b', held=True)
        self.assertEqual(compare_series(self.roots)['changed_inputs_by_field'],
                         dict(trades=1, bindings=1, retention=1))

    def test_same_order_is_not_evidence(self):
        with self.assertRaises(ValueError):
            compare_series([self.roots[0]] * 2)

    def test_changed_input_or_goal_rejected(self):
        folder = self.roots[1] / '1'
        self.save(folder, '02-rank-options.request', dict(state_hash='a', goal_id='other'))
        with self.assertRaises(ValueError):
            compare_series(self.roots)
        self.save(folder, '02-rank-options.request', dict(state_hash='b'))
        with self.assertRaises(ValueError):
            compare_series(self.roots)

    def test_unrelated_players_are_not_an_order_test(self):
        for root in self.roots:
            for position, name in enumerate(root.name):
                self.frame(root / str(position), name, player=name)
        with self.assertRaisesRegex(ValueError, 'same save and player'):
            compare_series(self.roots)

    def test_dataset_must_be_absent(self):
        (self.roots[0] / '0' / 'unused').touch()
        with self.assertRaises(ValueError):
            compare_series(self.roots)
