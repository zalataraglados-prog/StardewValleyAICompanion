"""Compare independent empty-ledger replays for a single adjacent sowing step on the farm.

This narrowly audits continuation of an existing batch. It cannot certify an empty-field
plan, multi-step production, a harvest, or native dispatch. Never outputs save data.
"""
import argparse
import json
from collections import Counter
from pathlib import Path

from trade_order_review import observe, read


def xy(row):
    return row['tile_x'], row['tile_y']


def packet(state, slot):
    """Use the packet in the bag. A predicted crop ID alone cannot identify a seed."""
    player = state['player']
    bag, = [row for row in player['inventory']['value'] if row['slot_index'] == slot]
    seed, = [row for row in player['seed_inventory']['value'] if row['slot_index'] == slot]
    if (bag['stack'] <= 0 or bag['item_id'] in ('770', 'MixedFlowerSeeds')
            or any(bag[k] != seed[k] for k in ('item_id', 'qualified_item_id', 'stack'))
            or seed['seed_id'] != bag['item_id']):
        raise ValueError('unconfirmed or random seed')
    return seed


def check_tile(state, seed, target):
    player = state['player']
    start = tuple(player['tile_' + axis]['value'] for axis in 'xy')
    if player['location_id']['value'] != 'Farm' or sum(abs(x - y) for x, y in zip(start, target)) != 1:
        raise ValueError('not an adjacent farm tile')
    crops = state['farm']['crops']['value']
    if any(xy(c) == target for c in crops) or not any(
            not c['dead'] and c['current_phase'] == 0 and c['day_of_current_phase'] == 0
            and c['harvest_source_seed_id'] == seed['item_id'] for c in crops):
        raise ValueError('occupied or no matching fresh planting')
    loc = state['current_location']
    dirt, = [row for row in loc['terrain_features']['value'] if xy(row) == target]
    tile, = [row for row in loc['planting_context']['value']['hoe_dirt_tiles'] if xy(row) == target]
    if (dirt['hoe_dirt_state'] != 1 or dirt['has_crop'] or tile['has_crop']
            or tile['is_garden_pot'] or tile['occupied_object_qualified_id']):
        raise ValueError('need empty watered soil')
    result, = [r for r in tile['seed_results'] if r['slot_index'] == seed['slot_index']]
    if result['seed_id'] != seed['item_id'] or not all(result[k] for k in (
            'hard_rule_allows_planting', 'can_plant_seeds_here', 'season_allowed',
            'can_mature_before_season_end_with_paddy_if_eligible')):
        raise ValueError('no matching legal in-season projection')


def check_readiness(queue, gate, stamp):
    item, = queue['items']
    if (gate['ready'] is not True or gate['status'] != 'ready' or gate['blocking_reasons']
            or gate['state_hash'] != queue['state_hash'] or gate['queue_id'] != queue['queue_id']
            or gate['queue_item_id'] != item['queue_item_id'] or gate['option_id'] != item['option_id']
            or not gate['current_ledger_id']
            or stamp != f"{gate['current_ledger_id']}:{gate['current_ledger_revision']}"):
        raise ValueError('stale or blocked pre-dispatch check')


def inspect(folder):
    doc = read(folder / 'before.json')
    plan = read(folder / 'plan.json')
    queue = read(folder / 'queue.json')
    if doc['state_hash'] != plan['state_hash'] or doc['state_hash'] != queue['state_hash']:
        raise ValueError('plan or queue refers to another snapshot')
    if not (any(s['kind'] == 'plant_seed' for s in plan['steps']) or
            any(i['option_id'] == 'executor.plant_seed' for i in queue['items'])):
        return False
    step, = plan['steps']
    item, = queue['items']
    if (step['kind'] != 'plant_seed' or step['target_location'] != 'Farm'
            or item['option_id'] != 'executor.plant_seed' or queue['status'] != 'pending'
            or item['status'] != 'pending' or item['blocking_reasons'] or item['missing_state_factors']):
        raise ValueError('need a single pending sowing action')
    params = item['normalized_command']['parameters']

    def one(name):
        value, = [row['value'] for row in params if row['name'] == name]
        return value

    seed = packet(doc['state'], int(one('inventory_slot_index')))
    target = tuple(step['target_tile_' + axis] for axis in 'xy')
    if (seed['slot_index'] != int(one('slot_index')) or seed['item_id'] != one('seed_id')
            or seed['stack'] != int(one('seed_stack_available'))
            or seed['qualified_item_id'] != one('qualified_item_id')
            or target != tuple(int(one('target_tile_' + axis)) for axis in 'xy')):
        raise ValueError('compiled command changed seed, stack, slot or target')
    check_tile(doc['state'], seed, target)
    ready, = folder.glob('*-dispatch-readiness.json')
    check_readiness(queue, read(ready), one('teacher_local_planting'))
    return True


def compare(before, after, pattern):
    def names(root):
        return {f.name for f in root.glob(pattern) if f.is_dir()}
    frames = names(before)
    if not frames or frames != names(after):
        raise ValueError('need the same nonempty frame set')
    counts = Counter()
    for name in sorted(frames):
        left, right = before / name, after / name
        if observe(left)[:2] != observe(right)[:2]:
            raise ValueError('inputs differ')
        old, new = inspect(left), inspect(right)
        label = {(True, True): 'continued', (False, True): 'added',
                 (True, False): 'removed', (False, False): 'neither'}
        counts[label[old, new]] += 1
    return dict(counts)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('before', type=Path)
    parser.add_argument('after', type=Path)
    parser.add_argument('--pattern', default='R1-*')
    args = parser.parse_args()
    print(json.dumps(compare(args.before, args.after, args.pattern), sort_keys=True))
