"""Small synthetic contracts. Times are test inputs, not estimates for the native game."""
import unittest
from dataclasses import replace

from efficiency import Demand, Event, Schedule, assess, compare, sensitivity
from replay import observed_windows, plan_frontier, projections


def route(*events):
    return Schedule('start', events)


class PlanTests(unittest.TestCase):
    def test_shared_route_and_multiple_effects(self):
        d = Demand('start', {'intro': 0, 'friend': 0, 'fish': 0, 'quest': 0},
                   {'intro': 1, 'friend': 20, 'quest': 1}, 60)
        talk = Event('talk', 10, 12, receive={'intro': 1, 'friend': 20})
        give = Event('deliver', 14, 15, {'fish': 1}, {'quest': 1})
        one = route(Event('out', 0, 10), talk, Event('catch', 12, 14, receive={'fish': 1}), give)
        two = route(*one.events[:-1], Event('return', 14, 24), Event('out2', 24, 34),
                    replace(give, start=34, end=35))
        self.assertEqual(20, compare(d, two, one)['minutes_saved'])
        self.assertIsNone(compare(d, two, route(*one.events[:-1]))['minutes_saved'])
        self.assertEqual('duplicate_or_unverified', assess(d, route(talk, talk))['status'])

    def test_upgrade_pays_only_if_reused(self):
        for uses in (1, 3):
            d = Demand('start', {'ore': 5, 'tool': 0, 'wood': 0}, {'wood': uses}, 200)
            old = route(*(Event(str(i), i*12, i*12+12, receive={'wood': 1}) for i in range(uses)))
            upgraded = route(Event('upgrade', 0, 10, {'ore': 5}, {'tool': 1}),
                             *(Event(str(i), 10+i*7, 17+i*7, receive={'wood': 1},
                                     requires={'tool': 1}) for i in range(uses)))
            result = compare(d, old, upgraded)
            self.assertEqual(uses * 5 - 10, result['minutes_saved'])
            self.assertEqual(-5, result['terminal_delta']['ore'])
            self.assertEqual('overdraw_or_reserved',
                             assess(replace(d, reserve={'ore': 1}), upgraded)['status'])

    def test_overnight_settlement_cannot_finance_early_seeds(self):
        d = Demand('start', {'gold': 0, 'pending': 0, 'seed': 0}, {'seed': 1}, 1500)
        sale = Event('ship', 1, 3, receive={'pending': 20})
        payment = Event('settle', 1440, 1440, {'pending': 20}, {'gold': 20}, passive=True)
        buy = Event('buy', 4, 5, {'gold': 20}, {'seed': 1})
        self.assertEqual('overdraw_or_reserved', assess(d, route(sale, payment, buy))['status'])
        self.assertEqual(3, assess(d, route(sale, payment, replace(buy, start=1440, end=1441)))['minutes'])

    def test_maturation_and_calendar(self):
        d = Demand('start', {'seed': 1, 'wet_crop': 0, 'fruit': 0, 'task': 0},
                   {'fruit': 1, 'task': 1}, 3200, checkpoints={1500: {'fruit': 1}})
        sow = Event('plant_and_water', 0, 10, {'seed': 1}, {'wet_crop': 1})
        grow = Event('grow', 10, 1450, {'wet_crop': 1}, {'fruit': 1}, passive=True)
        task = Event('visit', 20, 40, receive={'task': 1}, latest=50)
        self.assertEqual(30, assess(d, route(sow, grow, task))['minutes'])
        self.assertEqual('missed_checkpoint', assess(d, route(sow, replace(grow, end=2000), task))['status'])
        self.assertEqual('missed_window', assess(d, route(sow, grow, replace(task, end=55)))['status'])

    def test_cannot_sell_and_donate_same_item(self):
        d = Demand('start', {'item': 1, 'museum': 0, 'pending': 0}, {'museum': 1, 'pending': 10}, 10)
        both = route(Event('donate', 0, 1, {'item': 1}, {'museum': 1}),
                     Event('ship', 1, 2, {'item': 1}, {'pending': 10}))
        self.assertEqual('overdraw_or_reserved', assess(d, both)['status'])

    def test_safety_and_eligibility(self):
        d = Demand('start', {'energy': 8, 'hp': 9, 'bag': 1, 'ore': 0},
                   {'ore': 1}, 40, reserve={'hp': 5}, ceilings={'bag': 1})
        mine = Event('mine', 0, 5, {'energy': 8}, {'ore': 1})
        for status, plan in [
            ('unbound_or_blocked', Schedule('wrong', (mine,))),
            ('unbound_or_blocked', Schedule('start', (mine,), admitted=False)),
            ('duplicate_or_unverified', route(replace(mine, verified=False))),
            ('capacity', route(replace(mine, receive={'bag': 1, 'ore': 1}))),
            ('unknown_or_invalid_effect', route(replace(mine, spend={'unknown': 2}))),
            ('unknown_or_invalid_effect', route(replace(mine, spend={'energy': -1}))),
            ('overdraw_or_reserved', route(replace(mine, spend={'hp': 5}))),
            ('prerequisite', route(replace(mine, requires={'energy': 10}))),
            ('actor_time_conflict', route(mine, Event('other', 4, 6))),
        ]:
            self.assertEqual(status, assess(d, plan)['status'])
            self.assertIsNone(compare(d, route(mine), plan)['minutes_saved'])

    def test_shipping_partial_stack(self):
        snap = {'state_hash': 's', 'state': {'player': {k: {'value': v, 'status': 'available'}
                for k, v in {'energy': 30, 'inventory_capacity': {'empty_slots': 0, 'max_items': 1},
                             'inventory': [{'slot_index': 0, 'qualified_item_id': 'wood', 'stack': 2}]}.items()}}}
        steps = [dict(kind='ship_inventory_item_to_bin', step_id=i, estimated_minutes=1,
                      parameters=[dict(name=k, value=v) for k, v in
                                  dict(slot_index='0', expected_unit_price='2', quantity='1',
                                       qualified_item_id='wood').items()]) for i in ('a', 'b')]
        result = plan_frontier(snap, steps, {'a': 0, 'b': 0},
                               {i: (i, dict(pending_gold=2)) for i in ('a', 'b')})
        self.assertEqual([0, 1], [row['slot_delta'] for row in result])
        self.assertIsNone(result[0]['same_output_minutes_saved'])

    def test_fishing_outcomes_do_not_get_averaged_or_dropped(self):
        d = Demand('start', {'fish': 0}, {'fish': 1}, 60)
        base = route(Event('buy', 0, 12, receive={'fish': 1}))
        hit = route(Event('catch', 0, 5, receive={'fish': 1}))
        miss = route(Event('attempt', 0, 10), Event('buy', 10, 22, receive={'fish': 1}))
        scenarios = {'hit': (base, hit), 'miss': (base, miss)}
        self.assertEqual([-10, 7], sensitivity(d, scenarios)['bounds'])
        scenarios['late'] = (base, route(Event('catch', 0, 61, receive={'fish': 1})))
        self.assertIsNone(sensitivity(d, scenarios)['bounds'])

    def test_structured_social_gain_keeps_unknown_and_zero_distinct(self):
        delta = dict(name='expected_friendship_delta', value='0')
        row = dict(kind='social_talk_current', estimated_ticks=20, energy_cost=0,
                   expected_effect='expected_friendship_delta=100',
                   parameters=[dict(name='npc_name', value='Linus'), delta])
        state = {'quests': {}}
        self.assertEqual(0, projections(row, state)['friendship_if_success'])
        for invalid in ['', 'unknown', None, True, 1.2]:
            delta['value'] = invalid
            self.assertIsNone(projections(row, state)['friendship_if_success'])
        delta['value'] = '42'
        row['parameters'].append(dict(delta, value='23'))
        self.assertIsNone(projections(row, state)['friendship_if_success'])
        row['parameters'] = row['parameters'][:1]
        self.assertEqual(100, projections(row, state)['friendship_if_success'])

    def test_pickup_quantity_and_experience_prefer_ranked_fields_over_legacy_text(self):
        row = dict(kind='collect_spawned_object', estimated_ticks=50, energy_cost=0,
                   qualified_item_id='(O)16', quantity=2,
                   parameters=[dict(name='foraging_experience_on_success_min', value='7')],
                   expected_effect='projected_total_quantity=1;foraging_experience_on_success_min=90')
        structured = projections(row, {})
        self.assertEqual((2, 7), (structured['quantity_if_success'], structured['xp_if_success']))
        del row['parameters'], row['quantity']
        old = projections(row, {})
        self.assertEqual((1, 90), (old['quantity_if_success'], old['xp_if_success']))

    def test_tree_floor_uses_structured_json_without_splitting_its_contents(self):
        row = dict(kind='clear_obstacle_tile', estimated_ticks=20, energy_cost=1,
                   parameters=[dict(name='tree_chop_guaranteed_minimum_outputs_json',
                                    value='[{"qualifiedItemId":"a;b"}]'),
                               dict(name='expected_foraging_experience_delta', value='12')])
        self.assertEqual([{'qualifiedItemId': 'a;b'}], projections(row, {})['drop_floor_only'])
        row['parameters'].pop(0)
        row['expected_effect'] = 'tree_chop_guaranteed_minimum_outputs_json=[];other=1'
        self.assertEqual([], projections(row, {})['drop_floor_only'])

    def test_travel_is_not_talk(self):
        c = dict(kind='route_connector_tile', expected_effect='social_route_target_npc=Linus',
                 estimated_ticks=120, energy_cost=0)
        self.assertEqual('movement_only', projections(c, {})['scope'])

    def test_window_is_observational(self):
        frames = [dict(frame=i, day=1, area='x', bag={'fruit': 1} if i == 1 else {},
                       facts={'points.npc': 20} if i == 2 else {}) for i in range(3)]
        self.assertEqual([None, None, 20], observed_windows(frames)[0]['accompanying_changes']['points.npc'])
        frames[2]['day'] = 2
        self.assertFalse(observed_windows(frames))


if __name__ == '__main__':
    unittest.main()
