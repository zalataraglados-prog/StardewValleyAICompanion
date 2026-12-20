import unittest

from pickup_review import next_pickups, review_after_batch


def available(v):
    return dict(status='available', value=v)


class PickupReviewTests(unittest.TestCase):
    def setUp(self):
        self.slot = dict(slot_index=0, stack=5, maximum_stack_size=5, quality=0,
                         qualified_item_id='onion', runtime_type='StardewValley.Object', is_empty=False)
        self.item = dict(is_spawned_object=True, qualified_item_id='onion', type='StardewValley.Object',
                         tile_x=3, tile_y=7, projected_harvest_quality=0,
                         spawned_object_pickup_status='blocked_inventory_cannot_accept_primary_item')
        self.snapshot = dict(state_hash='initial', state=dict(
            player=dict(location_id=available('Farm'), inventory=available([self.slot])),
            current_location=dict(objects=available([self.item]))))
        self.sale = dict(target_location='Farm', kind='ship_inventory_item_to_bin',
                         parameters=[dict(name=k, value=v) for k, v in (
                             ('slot_index', '0'), ('qualified_item_id', 'onion'), ('quantity', '1'))])
        self.plan = dict(state_hash='initial', steps=[dict(target_location='Farm', kind='move_to_tile'),
                                                     self.sale])

    def hint(self):
        return next_pickups(self.snapshot, self.plan)[0]

    def test_partial_sale_is_not_an_empty_slot(self):
        self.assertEqual(self.hint()['recheck_after_step'], 2)
        self.assertEqual(self.hint()['reason'], 'matching_stack_decremented')
        self.assertEqual(self.slot['stack'], 5)
        self.item['qualified_item_id'] = 'horseradish'
        self.assertIsNone(self.hint()['recheck_after_step'])
        self.slot['stack'] = 1
        self.assertEqual(self.hint()['reason'], 'source_slot_emptied')

    def test_quality_and_identity(self):
        for q in [1, None]:
            self.item['projected_harvest_quality'] = q
            self.assertIsNone(self.hint()['reason'])
        self.item['projected_harvest_quality'] = 0
        self.slot['special_item'] = True
        self.assertIsNone(self.hint()['reason'])

    def test_unchanged_gates(self):
        self.item['spawned_object_pickup_status'] = 'ready'
        self.assertIsNone(self.hint()['reason'])
        self.item['spawned_object_pickup_status'] = 'blocked_required_quest_not_active'
        self.assertEqual(next_pickups(self.snapshot, self.plan), [])

    def test_foreign_and_stale_plans(self):
        self.plan['state_hash'] = 'other'
        with self.assertRaises(ValueError):
            self.hint()
        self.plan['state_hash'] = 'initial'
        self.sale['target_location'] = 'Town'
        with self.assertRaises(ValueError):
            self.hint()

    def test_no_overdraw_or_unmodeled_effects(self):
        self.slot['stack'] = 1
        self.plan['steps'].append(self.sale)
        with self.assertRaises(ValueError):
            self.hint()
        self.sale['kind'] = 'transfer_material'
        with self.assertRaises(ValueError):
            self.hint()

    def batch_data(self):
        from copy import deepcopy
        self.snapshot.update(save_id=available('a'), player_id=available('p'), game_tick=1)
        self.snapshot['state']['time'] = dict(total_days=available(1))
        self.plan['steps'] = [self.sale]
        after = deepcopy(self.snapshot)
        after.update(game_tick=2, state_hash='next')
        after['state']['player']['inventory']['value'][0]['stack'] -= 1
        after['state']['current_location']['objects']['value'][0]['spawned_object_pickup_status'] = 'ready'
        receipt = dict(before_state_hash='initial', option_id='executor.ship_inventory_item_to_bin',
                       status='applied', primitive_verification_status='verified', ship_slot_index=0,
                       ship_qualified_item_id='onion', ship_before_slot_stack=5, ship_after_slot_stack=4,
                       ship_bin_count_before=0, ship_bin_count_after=1)
        return receipt, after

    def batch(self, *, explicit=True, change=None):
        receipt, after = self.batch_data()
        if change:
            change(receipt, after)
        return review_after_batch(self.snapshot, self.plan, [(receipt, after)],
                                  ('Farm', 3, 7, 'onion', 0) if explicit else None)

    def test_followup_requires_external_target(self):
        self.assertFalse(self.batch(explicit=False)['review_at_end'])
        self.assertTrue(self.batch()['review_at_end'])

    def test_target_changed(self):
        for fields in (dict(projected_harvest_quality=1), dict(qualified_item_id='other'),
                       dict(is_spawned_object=False), dict(tile_y=8)):
            result = self.batch(change=lambda r, a: a['state']['current_location']['objects']['value'][0].update(fields))
            self.assertFalse(result['review_at_end'])

    def test_missing_target_during_walk_cannot_resume_by_coordinate(self):
        from copy import deepcopy
        ship, after = self.batch_data()
        start = deepcopy(self.snapshot)
        start.update(game_tick=0, state_hash='start')
        start['state']['player'].update(tile_x=available(1), tile_y=available(7))
        walk = dict(target_location='Farm', kind='move_to_tile', target_tile_x=2, target_tile_y=7)
        self.plan.update(state_hash='start', steps=[walk, self.sale])
        mid = deepcopy(self.snapshot)
        mid['state']['player'].update(tile_x=available(2), tile_y=available(7))
        mid['state']['current_location']['objects']['value'].clear()
        move = dict(before_state_hash='start', option_id='executor.move_to_tile',
                    status='applied', primitive_verification_status='verified')
        result = review_after_batch(start, self.plan, [(move, mid), (ship, after)], ('Farm', 3, 7, 'onion', 0))
        self.assertEqual(result['statuses'][1:], ['missing_or_changed', 'ready'])
        self.assertFalse(result['review_at_end'])

    def test_reject_broken_replay(self):
        for change in (lambda r, a: r.update(before_state_hash='stale'),
                       lambda r, a: r.update(primitive_verification_status='failed'),
                       lambda r, a: r.update(ship_bin_count_after=0),
                       lambda r, a: a.update(player_id=available('other')),
                       lambda r, a: a['state']['time'].update(total_days=available(2))):
            with self.assertRaises(ValueError):
                self.batch(change=change)
        with self.assertRaises(ValueError):
            review_after_batch(self.snapshot, self.plan, [])
