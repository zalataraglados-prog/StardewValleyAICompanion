"""Read-only pickup hints for a proposed same-map shipping batch.

A matching stack is a reason to recheck after a receipt, not permission to
pick up an item, an extra empty slot, or a predicted successful catch.
"""
import argparse
import json
from pathlib import Path

from replay import value


def next_pickups(snapshot, plan):
    state = snapshot['state']
    if not snapshot.get('state_hash') or plan.get('state_hash') != snapshot['state_hash']:
        raise ValueError('plan and snapshot differ')
    objects = value(state, 'current_location', 'objects')
    bag = value(state, 'player', 'inventory')
    location = value(state, 'player', 'location_id')
    if not location or objects is None or bag is None:
        raise ValueError('observation missing')
    slots = {x['slot_index']: x for x in bag}
    if len(slots) != len(bag):
        raise ValueError('ambiguous inventory')
    left = {idx: x['stack'] for idx, x in slots.items() if not x['is_empty']}
    if any(type(qty) is not int or qty <= 0 for qty in left.values()):
        raise ValueError('invalid stack')
    changes = []
    for index, step in enumerate(plan['steps'], 1):
        if step.get('target_location') != location:
            raise ValueError('unsupported route')
        if step['kind'] == 'move_to_tile':
            continue
        if step['kind'] != 'ship_inventory_item_to_bin':
            raise ValueError('unsupported inventory change')
        args = {p['name']: p['value'] for p in step['parameters']}
        if len(args) != len(step['parameters']):
            raise ValueError('ambiguous parameters')
        source = args.get('slot_index')
        if not isinstance(source, str) or not source.isdecimal():
            raise ValueError('invalid shipment slot')
        idx = int(source)
        if (idx not in left or left[idx] < 1 or args.get('quantity') != '1'
                or not args.get('qualified_item_id')
                or args['qualified_item_id'] != slots[idx]['qualified_item_id']):
            raise ValueError('invalid shipment')
        left[idx] -= 1
        changes.append((index, idx, left[idx]))

    hints = []
    for obj in objects:
        if not obj.get('is_spawned_object'):
            continue
        status = obj.get('spawned_object_pickup_status')
        if status not in ('ready', 'blocked_inventory_cannot_accept_primary_item'):
            continue
        key = obj['qualified_item_id']
        quality = obj.get('projected_harvest_quality')
        hint = dict(location=location, tile=[obj['tile_x'], obj['tile_y']], item=key,
                    quality=quality, status=status, recheck_after_step=None, reason=None)
        hints.append(hint)
        if status == 'ready':
            continue
        for index, idx, remaining in changes:
            row = slots[idx]
            if remaining == 0:
                hint.update(recheck_after_step=index, reason='source_slot_emptied')
                break
            if (row['qualified_item_id'] == key and type(quality) is int
                    and row['quality'] == quality and row['stack'] == row['maximum_stack_size']
                    and row['runtime_type'] == obj.get('type') == 'StardewValley.Object'
                    and row.get('special_state') is None and not row.get('special_item')
                    and not row.get('object_quest_item') and not row.get('object_big_craftable')):
                hint.update(recheck_after_step=index, reason='matching_stack_decremented')
                break
    return hints


def review_after_batch(snapshot, plan, transitions, target=None):
    """Audit a same-day shipment replay, with an optional external follow-up.

    target = (location, x, y, item, projected quality), taken at departure.
    A match only identifies an opportunity to replan. It cannot prove object
    continuity, authorize an action or establish a pickup receipt.
    """
    hints = next_pickups(snapshot, plan)
    if not plan['steps'] or not any(s['kind'] == 'ship_inventory_item_to_bin' for s in plan['steps']):
        raise ValueError('expected a shipment batch')
    if target is not None:
        matches = [h for h in hints if (h['location'], *h['tile'], h['item'], h['quality']) == target]
        if len(matches) != 1 or type(target[-1]) is not int:
            raise ValueError('ambiguous or missing departure target')

    def context(s):
        if any(s[key]['status'] != 'available' for key in ('save_id', 'player_id')):
            raise ValueError('identity unavailable')
        identity = (s['save_id']['value'], s['player_id']['value'],
                    value(s['state'], 'time', 'total_days'),
                    value(s['state'], 'player', 'location_id'))
        if any(v is None or v == '' for v in identity):
            raise ValueError('missing replay context')
        return identity

    def stack(s, slot, item):
        rows = [r for r in value(s['state'], 'player', 'inventory') if r['slot_index'] == slot]
        if len(rows) != 1 or (not rows[0]['is_empty'] and rows[0]['qualified_item_id'] != item):
            raise ValueError('shipment slot changed')
        return 0 if rows[0]['is_empty'] else rows[0]['stack']

    def observe(s):
        if target is None:
            return 'unspecified'
        _, x, y, item, quality = target
        objects = value(s['state'], 'current_location', 'objects')
        if objects is None:
            return 'unknown'
        rows = [o for o in objects if (o['tile_x'], o['tile_y']) == (x, y)]
        if len(rows) != 1 or not rows[0].get('is_spawned_object') or (
                rows[0].get('qualified_item_id'), rows[0].get('projected_harvest_quality')) != (item, quality):
            return 'missing_or_changed'
        return rows[0].get('spawned_object_pickup_status') or 'unknown'

    source = context(snapshot)
    statuses = [observe(snapshot)]
    for step, (receipt, after) in zip(plan['steps'], transitions, strict=True):
        kind = step['kind']
        if (receipt['before_state_hash'] != snapshot['state_hash'] or not after['state_hash']
                or receipt['option_id'] != 'executor.' + kind or receipt['status'] != 'applied'
                or receipt['primitive_verification_status'] != 'verified'
                or after['game_tick'] <= snapshot['game_tick'] or context(after) != source):
            raise ValueError('invalid replay transition')
        if kind == 'move_to_tile':
            if any(value(after['state'], 'player', 'tile_' + axis) != step['target_tile_' + axis]
                   for axis in ('x', 'y')):
                raise ValueError('movement endpoint mismatch')
        else:
            args = {p['name']: p['value'] for p in step['parameters']}
            slot, item = int(args['slot_index']), args['qualified_item_id']
            before = stack(snapshot, slot, item)
            if (receipt['ship_slot_index'] != slot or receipt['ship_qualified_item_id'] != item
                    or receipt['ship_before_slot_stack'] != before or receipt['ship_after_slot_stack'] != before - 1
                    or stack(after, slot, item) != before - 1
                    or receipt['ship_bin_count_after'] != receipt['ship_bin_count_before'] + 1):
                raise ValueError('shipment mismatch')
        statuses.append(observe(after))
        snapshot = after
    return dict(statuses=statuses, review_at_end=statuses[-1] == 'ready' and
                all(s in ('ready', 'blocked_inventory_cannot_accept_primary_item') for s in statuses))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('snapshot', type=Path)
    parser.add_argument('plan', type=Path)
    args = parser.parse_args()
    print(json.dumps(next_pickups(json.loads(args.snapshot.read_bytes()),
                                  json.loads(args.plan.read_bytes())), indent=2))
