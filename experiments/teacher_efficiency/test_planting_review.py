import unittest

from planting_review import packet, check_tile, check_readiness


class PlantingReviewTests(unittest.TestCase):
    def setUp(self):
        self.seed = dict(item_id='472', qualified_item_id='(O)472', slot_index=2, seed_id='472', stack=2)
        self.bag = dict(self.seed)
        self.dirt = dict(tile_x=5, tile_y=6, hoe_dirt_state=1, has_crop=False)
        self.result = dict(slot_index=2, seed_id='472', hard_rule_allows_planting=True,
                           can_plant_seeds_here=True, season_allowed=True,
                           can_mature_before_season_end_with_paddy_if_eligible=True)
        self.tile = dict(self.dirt, is_garden_pot=False, occupied_object_qualified_id=None,
                         seed_results=[self.result])
        self.crop = dict(tile_x=4, tile_y=5, current_phase=0, day_of_current_phase=0,
                         dead=False, harvest_source_seed_id='472')
        self.state = dict(
            player=dict(inventory=dict(value=[self.bag]), seed_inventory=dict(value=[self.seed]),
                        tile_x=dict(value=5), tile_y=dict(value=5), location_id=dict(value='Farm')),
            farm=dict(crops=dict(value=[self.crop])),
            current_location=dict(terrain_features=dict(value=[self.dirt]),
                                  planting_context=dict(value=dict(hoe_dirt_tiles=[self.tile]))))

    def test_same_batch(self):
        check_tile(self.state, packet(self.state, 2), (5, 6))

    def test_mixed_packet_without_changing_projected_seed(self):
        for row in (self.bag, self.seed):
            row.update(item_id='770', qualified_item_id='(O)770')
        with self.assertRaises(ValueError):
            packet(self.state, 2)

    def test_stack_slot_and_packet_must_agree(self):
        for key, value in [('stack', 1), ('slot_index', 3), ('item_id', '474')]:
            with self.subTest(key=key), self.assertRaises(ValueError):
                self.bag.update(self.seed, **{key: value})
                packet(self.state, 2)

    def test_require_adjacent_not_diagonal(self):
        self.state['player']['tile_x']['value'] = 6
        with self.assertRaisesRegex(ValueError, 'adjacent'):
            check_tile(self.state, self.seed, (5, 6))

    def test_reject_stale_or_blocked_evidence(self):
        for row, key, value in [
                (self.crop, 'harvest_source_seed_id', '474'), (self.crop, 'day_of_current_phase', 1),
                (self.dirt, 'hoe_dirt_state', 0), (self.tile, 'has_crop', True),
                (self.tile, 'occupied_object_qualified_id', '(O)130'), (self.result, 'slot_index', 1),
                (self.result, 'can_mature_before_season_end_with_paddy_if_eligible', False)]:
            old = row[key]
            with self.subTest(key=key), self.assertRaises(ValueError):
                row[key] = value
                check_tile(self.state, self.seed, (5, 6))
            row[key] = old

    def test_readiness_requires_same_ledger_and_queue(self):
        item = dict(option_id='executor.plant_seed', queue_item_id='item')
        queue = dict(items=[item], state_hash='snapshot', queue_id='q')
        gate = dict(item, state_hash='snapshot', queue_id='q', current_ledger_id='ledger',
                    current_ledger_revision=2, ready=True, status='ready', blocking_reasons=[])
        check_readiness(queue, gate, 'ledger:2')
        for changed in [dict(current_ledger_revision=3), dict(queue_id='other'), dict(ready=False),
                        dict(state_hash='stale'), dict(queue_item_id='other')]:
            with self.subTest(changed=changed), self.assertRaises(ValueError):
                check_readiness(queue, dict(gate, **changed), 'ledger:2')
