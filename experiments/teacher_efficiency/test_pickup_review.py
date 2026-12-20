import unittest

from pickup_review import next_pickups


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
