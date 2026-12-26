"""Compare unmodified-ledger replay series by input, without dispatch or raw output.

Pass independent directories of zero-padded frame folders, once per starting input. Use a fresh backend
with the same empty ledger for each series. Do not mix in writes or receipts.
"""
import argparse
import hashlib
import json
from collections import Counter, defaultdict
from pathlib import Path


def read(path):
    return json.loads(path.read_bytes())


def observe(folder):
    source = (folder / 'before.json').read_bytes()
    snapshot = json.loads(source)
    identity = tuple(snapshot[field]['value'] for field in ('save_id', 'player_id'))
    if not all(identity) or any(snapshot[field]['status'] != 'available' for field in ('save_id', 'player_id')):
        raise ValueError('need a known save and player')
    state = snapshot['state_hash']
    request = read(folder / '02-rank-options.request.json')
    result = read(folder / '02-rank-options.json')
    availability = result['availability']
    goal = result['goal_resolution']
    if not state or state != request['state_hash'] or state != availability['state_hash'] or (
            state != goal['source_state_hash']):
        raise ValueError('rank request or result belongs to a different state')
    # Compare the same inputs only. In particular, do not mix a direction
    # reselection request with the original request for the same frame.
    # The endpoint binds JSON fields case-insensitively. Reject ambiguous
    # aliases even when every frame carries the same model selection.
    options = {}
    for field, value in request.items():
        name = field.lower()
        if name in options:
            raise ValueError('only empty baseline replays can be compared (duplicate field)')
        options[name] = value
    # An omitted/blank path resolves to the backend's default dataset. An
    # inline report or experimental student bypasses dataset loading entirely.
    dataset = options.get('dataset_path')
    if (options.get('experimental_student_id') not in (None, 'default')
            or options.get('training_report') is not None
            or options.get('require_structured_policy') or options.get('policy_checkpoint_path')
            or not isinstance(dataset, str) or not dataset.strip() or Path(dataset).exists()):
        raise ValueError('only empty baseline replays can be compared')
    request = {k: v for k, v in request.items() if k.lower() != 'dataset_path'}
    key = (hashlib.sha256(source).digest(), json.dumps(request, sort_keys=True))
    trades, bindings, notes = [], [], []
    bound = set(goal.get('bound_candidate_ids', []))
    for option in availability['options']:
        name = option['option_id']
        if name not in ('economy.ship_items', 'economy.sell_items'):
            continue
        notes.extend((name, line) for line in option.get('availability_notes', [])
                     if line.startswith(('teacher_development_stock_retained;', 'teacher_production_material_required;')))
        for event in option['event_candidates']:
            cid = event['candidate_id']
            if cid in bound:
                bindings.append((name, cid))
            trades.append((name, cid, event.get('available'), event.get('quantity'),
                           event.get('unit_price'), tuple(sorted(event.get('block_reasons', [])))))
    return identity, key, dict(
        trades=Counter(trades), bindings=Counter(bindings), retention=Counter(notes),
        replacements=availability.get('teacher_trade_replacement_gold', {}),
        direction=(goal['status'], goal.get('direction_id')),
    )


def compare_series(series):
    if len(series) < 2:
        raise ValueError('need two or more independent series')
    by_input = defaultdict(list)
    identities = set()
    for run, root in enumerate(series):
        if not root.is_dir():
            raise ValueError('missing replay directory')
        for index, folder in enumerate(sorted(p for p in root.iterdir() if p.is_dir())):
            identity, key, observation = observe(folder)
            identities.add(identity)
            by_input[key].append((run, index, observation))
    if len(identities) != 1:
        raise ValueError('must use the same save and player')
    if len(by_input) < 2:
        raise ValueError('need at least two distinct frame requests')
    differences = Counter()
    for entries in by_input.values():
        runs = {run for run, _, _ in entries}
        starts = {run for run, pos, _ in entries if pos == 0}
        if len(runs) != len(series) or not starts or starts == runs:
            raise ValueError('each input must be first in one run and later in another')
        first = entries[0][2]
        for field in first:
            if any(other[field] != first[field] for _, _, other in entries[1:]):
                differences[field] += 1
    return dict(inputs=len(by_input), requests=sum(map(len, by_input.values())), changed_inputs_by_field=dict(differences))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('series', type=Path, nargs='+')
    result = compare_series(parser.parse_args().series)
    print(json.dumps(result, sort_keys=True))
    raise SystemExit(int(bool(result['changed_inputs_by_field'])))
