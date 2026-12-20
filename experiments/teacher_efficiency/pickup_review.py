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


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('snapshot', type=Path)
    parser.add_argument('plan', type=Path)
    args = parser.parse_args()
    print(json.dumps(next_pickups(json.loads(args.snapshot.read_bytes()),
                                  json.loads(args.plan.read_bytes())), indent=2))
