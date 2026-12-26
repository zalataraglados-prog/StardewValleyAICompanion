import unittest

from ingredient_trade_review import BIN, SHOP, classify


class IngredientReviewTests(unittest.TestCase):
    def setUp(self):
        self.event = dict(candidate_id='a', available=True, qualified_item_id='item',
                          quantity=1, full_shipment_contributes=True,
                          parameters=[dict(name='teacher_first_shipment_only', value='true')])
        self.offer = dict(option_id=BIN, event_candidates=[self.event])
        self.request = dict(ranked_event_candidates=[dict(candidate_id='next', option_id='other')])
        self.plan = dict(candidate_audit=[dict(candidate_id='next', decision='accepted')])
        self.queue = dict(status='pending', items=[dict(status='pending', blocking_reasons=[])])
        self.goal = dict(status='resolved')
        self.handoff = dict(crop=False, defer=False)

    def flags(self):
        return classify([self.offer], self.goal, self.request, self.plan, self.queue, self.handoff, 'item')

    def test_first_shipment_is_not_an_ordinary_sale(self):
        self.assertEqual(self.flags(), {'collection_only', 'pending'})
        self.event['parameters'] = []
        self.assertEqual(self.flags(), {'bin', 'pending'})

    def test_whole_stack_or_shop_cannot_use_collection_exception(self):
        self.event['quantity'] = 2
        with self.assertRaises(ValueError):
            self.flags()
        self.event['quantity'] = 1
        self.offer['option_id'] = SHOP
        with self.assertRaises(ValueError):
            self.flags()

    def test_compiled_secondary_trade_and_shop_route_are_visible(self):
        self.event.update(parameters=[], kind='route_connector_tile')
        self.offer['option_id'] = SHOP
        self.request['ranked_event_candidates'].append(dict(self.event, option_id=SHOP))
        self.plan['candidate_audit'].append(dict(candidate_id='a', decision='accepted'))
        self.assertEqual(self.flags(), {'shop', 'selected', 'pending'})
        self.goal['bound_candidate_ids'] = ['a']
        self.assertIn('bound', self.flags())

    def test_empty_or_blocked_queue_is_not_progress(self):
        self.queue['items'][0]['blocking_reasons'] = ['missing']
        self.assertIn('unverified', self.flags())
        self.queue['items'] = []
        self.assertIn('unverified', self.flags())
        self.goal['status'] = 'planning_handoff_required'
        self.handoff['crop'] = True
        self.assertIn('crop_review', self.flags())
        self.handoff['defer'] = True
        self.assertIn('unverified', self.flags())

    def test_unknown_accepted_candidate_is_not_a_pass(self):
        self.request['ranked_event_candidates'] = []
        with self.assertRaises(ValueError):
            self.flags()

    def test_bound_trade_cannot_hide_by_disappearing_before_compile(self):
        self.goal['bound_candidate_ids'] = ['a']
        self.assertIn('bound', self.flags())

    def test_duplicate_first_shipment_does_not_grant_an_extra_unit(self):
        self.offer['event_candidates'].append(dict(self.event, candidate_id='b'))
        with self.assertRaises(ValueError):
            self.flags()

    def test_collection_goal_is_counted_and_unbound_or_wrong_goal_is_flagged(self):
        self.request['ranked_event_candidates'].append(dict(self.event, option_id=BIN))
        self.plan['candidate_audit'].append(dict(candidate_id='a', decision='accepted'))
        self.goal['direction_id'] = 'complete_full_shipment'
        self.assertIn('exception_leak', self.flags())
        self.goal['bound_candidate_ids'] = ['a']
        self.assertIn('collection_selected', self.flags())
        self.assertNotIn('exception_leak', self.flags())
        self.goal['direction_id'] = 'earn_money'
        self.assertIn('exception_leak', self.flags())
