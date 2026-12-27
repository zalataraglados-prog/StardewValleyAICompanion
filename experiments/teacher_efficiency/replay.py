"""Offline shadow. Candidate data in, then separate observed outcomes; never feeds the planner."""
import argparse
import hashlib
import json
import re
from collections import Counter
from pathlib import Path

from efficiency import Demand, Event, Schedule, compare


def load(path):
    return json.loads(path.read_bytes())


def value(state, section, key):
    field = state[section].get(key, {})
    return field.get('value') if field.get('status') == 'available' else None


def context(snapshot):
    s = snapshot['state']
    result = {}
    def put(name, number):
        if type(number) in (int, float, bool):
            result[name] = int(number) if type(number) is bool else number

    for key in ('money', 'total_money_earned', 'energy', 'health', 'deepest_mine_level',
                'has_skull_key', 'has_rusty_key', 'farmhouse_upgrade_level', 'married_or_roommate'):
        put(key, value(s, 'player', key))
    for key in ('machines', 'buildings', 'animals', 'pets'):
        rows = value(s, 'farm', key)
        if isinstance(rows, list):
            put('observed.' + key, len(rows))
    for key in ('shipping_collection', 'fish_collection', 'artifact_collection',
                'mineral_collection', 'achievements', 'crafting_recipes', 'cooking_recipes'):
        rows = value(s, 'world_progress', key)
        if isinstance(rows, (dict, list)):
            put('entries.' + key, len(rows))
    for section, key, fields in (
        ('world_progress', 'community_center', ('complete_bundle_count', 'completed')),
        ('world_progress', 'golden_walnuts', ('found', 'current')),
        ('world_progress', 'perfection', ('percent_complete',)),
        ('player', 'inventory_capacity', ('empty_slots', 'max_items')),
    ):
        for name in fields:
            put(key + '.' + name, (value(s, section, key) or {}).get(name))
    put('grandpa_score', value(s, 'farm', 'grandpa_score'))
    for skill in (value(s, 'player', 'skills_detail') or {}).get('skills', []):
        put('xp.' + skill['skill_id'], skill.get('experience'))
    crops = value(s, 'farm', 'crops')
    if isinstance(crops, list):
        live = [c for c in crops if c.get('dead') is False]
        put('live_crops', len(live))
        put('wet_live_crops', sum(c.get('watered') is True for c in live))
    for npc in value(s, 'npcs', 'friendships') or []:
        for k in ('points', 'gifts_today'):
            put(k + '.' + npc['npc_name'], npc.get(k))
    for quest in value(s, 'quests', 'active_quests') or []:
        data = quest.get('per_type_fields') or {}
        if data.get('available') and data.get('total_to_greet') and isinstance(data.get('who_to_greet'), list):
            put('introductions', data['total_to_greet'] - len(data['who_to_greet']))
    return result


def projection_parameter(candidate, key, *, field=None):
    """Only legacy rows without a structured value may use the old effect string."""
    if field and field in candidate:
        return candidate[field]
    matches = [p.get('value') for p in candidate.get('parameters') or [] if p['name'] == key]
    if matches:
        return matches[0] if len(matches) == 1 else None
    match = re.search(r'(?:^|;)' + re.escape(key) + r'=([^;]+)(?:;|$)', candidate.get('expected_effect') or '')
    return match[1] if match else None


def projection_int(candidate, key, *, field=None):
    raw = projection_parameter(candidate, key, field=field)
    if type(raw) is int:
        return raw
    return int(raw) if isinstance(raw, str) and re.fullmatch(r'-?\d+', raw) else None


def projections(c, state):
    # Never credit intermediate travel, possible drops or a future sale as owned goods.
    kind = c['kind']
    out = dict(kind=kind, ticks=c['estimated_ticks'], energy=c['energy_cost'])
    if kind == 'ship_inventory_item_to_bin':
        out.update(pending_gold=c['total_value'], spent={c['qualified_item_id']: c['quantity']})
    elif kind == 'social_talk_current':
        npc = next((p['value'] for p in c['parameters'] if p['name'] == 'npc_name'), None)
        out.update(npc=npc, friendship_if_success=projection_int(c, 'expected_friendship_delta'))
        for quest in value(state, 'quests', 'active_quests') or []:
            info = quest.get('per_type_fields') or {}
            if info.get('available') and npc in (info.get('who_to_greet') or []):
                out['introduction_opportunity'] = True
    elif kind == 'collect_spawned_object':
        out.update(item=c['qualified_item_id'],
                   quantity_if_success=projection_int(c, 'projected_total_quantity', field='quantity'),
                   xp_if_success=projection_int(c, 'foraging_experience_on_success_min'))
    elif kind == 'clear_obstacle_tile':
        drops = projection_parameter(c, 'tree_chop_guaranteed_minimum_outputs_json')
        out.update(drop_floor_only=json.loads(drops) if drops else None,
                   xp_if_success=next((int(p['value']) for p in c['parameters']
                                      if p['name'] == 'expected_foraging_experience_delta'), None))
    elif kind == 'route_connector_tile':
        out['scope'] = 'movement_only'
    elif kind.startswith('recovery_'):
        out['scope'] = 'mandatory_unscored'
    else:
        out['scope'] = 'unknown_unscored'
    return out


def plan_frontier(snapshot, steps, energy, sources):
    """Price the remaining suffix at each terminal result. No reordering or alternate routes."""
    s = snapshot['state']
    capacity = value(s, 'player', 'inventory_capacity')
    stock = {'pending_increment': 0, 'slots': capacity['empty_slots'], 'energy': value(s, 'player', 'energy')}
    slots = {str(r['slot_index']): r for r in value(s, 'player', 'inventory') if r.get('qualified_item_id')}
    stock.update({'bag.' + k: v['stack'] for k, v in slots.items()})
    events, elapsed, levels, seen, options = [], 0, Counter(), set(), []
    for step in steps:
        cost = step['estimated_minutes']
        if type(cost) is not int or cost <= 0:
            return None
        spend, gain = {'energy': energy[step['step_id']]}, {}
        key, projection = sources[step['step_id']]
        kind = step['kind']
        if kind != 'move_to_tile':
            if key in seen:
                return None
            seen.add(key)
        if kind == 'ship_inventory_item_to_bin':
            params = {p['name']: p['value'] for p in step['parameters']}
            slot = params['slot_index']
            row = slots[slot]
            amount, price = int(params['quantity']), int(params['expected_unit_price'])
            asset = 'bag.' + slot
            if (row['qualified_item_id'] != params['qualified_item_id']
                    or not 0 < amount <= stock[asset] + levels[asset] or price < 0
                    or amount * price != projection['pending_gold']):
                raise ValueError('inconsistent shipment')
            spend[asset] = amount
            gain = {'pending_increment': amount * price, 'slots': int(amount == stock[asset] + levels[asset])}
        elif kind == 'clear_obstacle' and projection.get('drop_floor_only'):
            gain['cleared.' + key] = 1
            gain['xp.foraging.increment'] = projection['xp_if_success']
            # Deliberately keep drops outside inventory. They cannot fund crafting.
            for drop in projection['drop_floor_only']:
                gain['ground.' + drop['qualifiedItemId'] + '.' + str(drop['quality'])] = drop['quantityMin']
        elif kind == 'social_interact' and projection.get('npc'):
            npc = projection['npc']
            gain['talk.' + npc] = 1
            gain['friendship.increment.' + npc] = projection['friendship_if_success']
            if projection.get('introduction_opportunity'):
                gain['introduction.opportunity.' + npc] = 1
        elif kind == 'collect_spawned_object' and projection.get('quantity_if_success') == 1:
            # Only value a single new stack when space is certain.
            if stock['slots'] + levels['slots'] < 1 or any(
                    item['qualified_item_id'] == projection['item'] for item in slots.values()):
                return None
            spend['slots'] = 1
            gain['pickup.' + key] = 1
            gain['xp.foraging.increment'] = projection['xp_if_success']
        elif kind != 'move_to_tile':
            return None
        if any(type(n) is not int or n < 0 for n in [*spend.values(), *gain.values()]):
            return None
        for resource in gain:
            stock.setdefault(resource, 0)
        levels.update(gain)
        levels.subtract(spend)
        events.append(Event(step['step_id'], elapsed, elapsed + cost, spend, gain))
        elapsed += cost
        if gain:
            floor = {k: stock[k] + v for k, v in levels.items() if v > 0}
            if not floor:
                continue
            options.append(dict(through=len(events), minutes=elapsed, pending_increment=levels['pending_increment'],
                                slot_delta=levels['slots'], floor=floor))
    if not options:
        return None
    origin = snapshot['state_hash']
    reference = Schedule(origin, tuple(events))
    full_floor = Demand(origin, stock, options[-1]['floor'], elapsed, ceilings={'slots': capacity['max_items']})
    for row in options:
        # Each row is a different service level, never a substitute for the requested goal.
        demand = Demand(origin, stock, row['floor'], elapsed, ceilings={'slots': capacity['max_items']})
        proposal = Schedule(origin, tuple(events[:row['through']]))
        row['vs_full_at_this_floor'] = compare(demand, reference, proposal)
        row['same_output_minutes_saved'] = compare(full_floor, reference, proposal)['minutes_saved']
    return options


def review(folder, snapshot):
    plan, queue, rank = [load(folder / (name + '.json')) for name in ('plan', 'queue', 'rank')]
    h = snapshot['state_hash']
    if plan.get('plan_id') != queue.get('source_model_output_id'):
        raise ValueError('queue not bound to plan')
    if not h or any(x['state_hash'] != h for x in (plan, queue, rank['availability'])):
        raise ValueError('mismatched replay origin')
    steps, items = plan['steps'], queue['items']
    if [s['step_id'] for s in steps] != [i['source_action_id'] for i in items]:
        raise ValueError('plan/queue mismatch')
    candidates = rank['ranked_event_candidates']
    indexed = {c['candidate_id']: c for c in candidates}
    if len(indexed) != len(candidates):
        raise ValueError('duplicate candidate')
    binding = rank.get('goal_resolution') or {}
    if binding.get('source_state_hash') and binding['source_state_hash'] != h:
        raise ValueError('mismatched goal origin')
    bound = set(binding.get('bound_candidate_ids', []))
    result = dict(state_hash=h, direction=binding.get('direction_id'), status=queue['status'],
                  candidates={k: dict(projections(c, snapshot['state']), bound=k in bound,
                                      timeline=c['timeline_status'], available=c['available'])
                              for k, c in indexed.items()})
    if (not steps or queue['status'] != 'pending'
            or any(i['blocking_reasons'] or i['status'] != 'pending' for i in items)):
        result['scope'] = 'blocked'
        return result
    energy, seen, kinds, sources = {}, set(), [], {}
    selected = []
    for step in steps:
        keys = [x.split(':', 1)[1] for x in step['preconditions'] if x.startswith('candidate_id:')]
        if len(keys) != 1 or keys[0] not in indexed:
            raise ValueError('missing source candidate')
        key = keys[0]
        c = indexed[key]
        sources[step['step_id']] = key, result['candidates'][key]
        if c['timeline_status'] == 'blocked' or not c['available'] or c['block_reasons']:
            result['scope'] = 'blocked'
            return result
        energy[step['step_id']] = 0 if key in seen else c['energy_cost']
        if key not in seen:
            selected.append(key)
        seen.add(key)
        kinds.append(step['kind'])
    result.update(selected=selected, minutes=sum(s['estimated_minutes'] for s in steps),
                  energy=sum(energy.values()), steps=kinds, scope='projected_only')
    if set(kinds) <= {'wait_ticks', 'close_menu'}:
        result['scope'] = 'mandatory_unscored'
    elif set(kinds) <= {'move_to_tile', 'traverse_connector'}:
        result['scope'] = 'movement_only'
    else:
        result['prefixes'] = plan_frontier(snapshot, steps, energy, sources)
        if not result['prefixes']:
            result['scope'] = 'incomplete_effects'
    return result


def observed_windows(frames):
    # Temporal coincidence only. A later frame is never an input to review().
    windows = []
    for a, b, c in zip(frames, frames[1:], frames[2:]):
        if a['day'] is None or len({f['day'] for f in (a, b, c)}) != 1:
            continue
        if not a['area'] or len({f['area'] for f in (a, b, c)}) != 1:
            continue
        if any(f['bag'] is None for f in (a, b, c)):
            continue
        if a['bag'] != c['bag']:
            continue
        extra = Counter(b['bag']) - Counter(a['bag'])
        if sum(extra.values()) != 1 or Counter(a['bag']) - Counter(b['bag']):
            continue
        # Missing friendship rows stay unknown; never impute zero points.
        changes = {k: [a['facts'].get(k), b['facts'].get(k), v] for k, v in c['facts'].items()
                   if (k.startswith(('gifts_today.', 'points.', 'xp.')) or k == 'introductions')
                   and a['facts'].get(k) != v}
        if changes:
            windows.append(dict(frames=[a['frame'], b['frame'], c['frame']],
                                transient_item=next(iter(extra)), accompanying_changes=changes))
    return windows


def replay(session, receipt, plans):
    outputs, frames, identity = {}, [], None
    folders = {int(p.parent.name): p.parent for p in plans.glob('[0-9]*/plan.json')}
    files = sorted((f for f in load(receipt)['files'] if f['path'].startswith('snapshots/')),
                   key=lambda f: f['path'])
    for i, row in enumerate(files, 1):
        path = session / row['path']
        if path.parent.resolve() != (session / 'snapshots').resolve() or not path.name.startswith(f'snapshot-{i:05d}-'):
            raise ValueError('unexpected source sequence')
        blob = path.read_bytes()
        if hashlib.sha256(blob).hexdigest() != row['sha256']:
            raise ValueError('snapshot receipt mismatch')
        snapshot = json.loads(blob)
        binding = tuple(value(snapshot['state'], 'identity', k) for k in ('save_id', 'player_id'))
        if None in binding or binding != (snapshot['save_id']['value'], snapshot['player_id']['value']):
            raise ValueError('missing or inconsistent identity')
        if identity is not None and binding != identity:
            raise ValueError('different session identity')
        identity = binding
        if i in folders:
            d = folders[i]
            if hashlib.sha256((d / 'before.json').read_bytes()).hexdigest() != row['sha256']:
                raise ValueError('replay input changed')
            outputs[i] = review(d, snapshot)
        s = snapshot['state']
        inv = value(s, 'player', 'inventory')
        bag = None
        if isinstance(inv, list):
            bag = Counter()
            for item in inv:
                if item['qualified_item_id']:
                    bag[item['qualified_item_id'] + '/' + str(item['quality'])] += item['stack']
        frames.append(dict(frame=i, bag=bag, day=value(s, 'time', 'total_days'), time=value(s, 'time', 'time'),
                           area=value(s, 'player', 'location_id'), facts=context(snapshot)))
    if not frames or not folders or folders.keys() != outputs.keys():
        raise ValueError('incomplete replay')
    return dict(scope='offline_only', observed_windows=observed_windows(frames), training=False, observations=frames, projections=outputs,
                summary=dict(frames=len(frames), plans=len(outputs),
                             ranked_rows=sum(len(r['candidates']) for r in outputs.values()),
                             scopes=Counter(r['scope'] for r in outputs.values()),
                             prefix_checks=sum(len(r.get('prefixes') or []) for r in outputs.values())))


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    for name in ('session', 'receipt', 'plans', 'output'):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    data = replay(args.session, args.receipt, args.plans)
    args.output.write_text(json.dumps(data, ensure_ascii=False, allow_nan=False), encoding='utf-8')
    print(json.dumps(data['summary']))
