"""Audit one material across matching, independent baseline replays. Never dispatches actions."""
import argparse
import json
from collections import Counter
from pathlib import Path

from trade_order_review import observe, read


BIN = 'economy.ship_items'
SHOP = 'economy.sell_items'


def classify(offers, goal, request, plan, queue, handoff, item):
    """Separate first-shipment eligibility, ordinary trades and the actual compiled choice."""
    flags = set()
    limited = set()
    bound = set(request.get('primary_candidate_ids') or []) | set(goal.get('bound_candidate_ids') or [])
    for option in offers:
        name = option['option_id']
        if name not in (BIN, SHOP):
            continue
        for row in option['event_candidates']:
            if row.get('qualified_item_id') != item:
                continue
            if row['candidate_id'] in bound:
                flags.add('bound')
            if not row.get('available'):
                continue
            if any(p['name'] == 'teacher_first_shipment_only' and p['value'] == 'true'
                   for p in row.get('parameters', [])):
                if (name != BIN or row.get('quantity') != 1 or
                        not row.get('full_shipment_contributes') or 'collection_only' in flags):
                    raise ValueError('invalid first-shipment exception')
                flags.add('collection_only')
                limited.add(row['candidate_id'])
            else:
                flags.add('bin' if name == BIN else 'shop')
    accepted = {r['candidate_id'] for r in plan['candidate_audit'] if r['decision'] == 'accepted'}
    rows = request['ranked_event_candidates']
    if not accepted.issubset({r['candidate_id'] for r in rows}):
        raise ValueError('unidentified accepted candidate')
    for row in rows:
        if row['option_id'] in (BIN, SHOP) and row.get('qualified_item_id') == item:
            if row['candidate_id'] in bound:
                flags.add('bound')
            if row['candidate_id'] in accepted:
                flags.add('selected')
    if handoff['crop'] and not handoff['defer'] and goal['status'] == 'planning_handoff_required':
        flags.add('crop_review')
    elif (accepted and queue['status'] == 'pending' and queue['items'] and
          all(i['status'] == 'pending' and not i['blocking_reasons'] for i in queue['items'])):
        flags.add('pending')
    else:
        flags.add('unverified')
    full = goal.get('direction_id') == 'complete_full_shipment'
    if limited & bound:
        flags.add('collection_bound' if full else 'exception_leak')
    if limited & accepted:
        flags.add('collection_selected' if full and (limited & accepted) <= bound else 'exception_leak')
    return flags


def frame(folder, item):
    _, key, _ = observe(folder)
    rank = read(folder / '02-rank-options.json')
    req = read(folder / '03-compile.request.json')
    plan = read(folder / 'plan.json')
    queue = read(folder / 'queue.json')
    state = rank['availability']['state_hash']
    if any(doc['state_hash'] != state for doc in (req, plan, queue)):
        raise ValueError('compile result or request belongs to another state')
    return key, classify(rank['availability']['options'], rank['goal_resolution'], req, plan,
                         queue, read(folder / 'handoff-probe.json'), item)


def review(old, new, item, pattern):
    def frames(root):
        return {p.name for p in root.glob(pattern) if p.is_dir()}
    names = frames(old)
    if not names or names != frames(new):
        raise ValueError('missing or mismatched frames')
    before, after, follow = Counter(), Counter(), Counter()
    for name in sorted(names):
        left, a = frame(old / name, item)
        right, b = frame(new / name, item)
        if left != right:
            raise ValueError('different source snapshot or ranking request')
        before.update(a)
        after.update(b)
        if 'selected' in a:
            follow.update(b & {'pending', 'crop_review', 'unverified'})
    return dict(frames=len(names), before=dict(before), after=dict(after), previously_selected=dict(follow))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('before', type=Path)
    parser.add_argument('after', type=Path)
    parser.add_argument('item', help='qualified item id')
    parser.add_argument('--pattern', default='R1-*')
    args = parser.parse_args()
    print(json.dumps(review(args.before, args.after, args.item, args.pattern), sort_keys=True))
