"""Read-only comparison of two supplied schedules. Never generates or approves actions."""
from dataclasses import dataclass, field
from math import isfinite


@dataclass(frozen=True)
class Event:
    key: str                        # physical occurrence, not one key per goal it advances
    start: int                      # absolute game minutes on the same calendar
    end: int
    spend: dict = field(default_factory=dict)
    receive: dict = field(default_factory=dict)
    requires: dict = field(default_factory=dict)
    latest: int | None = None
    passive: bool = False           # settlement, maturation etc. do not occupy the actor
    verified: bool = True


@dataclass(frozen=True)
class Schedule:
    origin: str
    events: tuple
    admitted: bool = True


@dataclass(frozen=True)
class Demand:
    # Resources use the caller's physical keys, including quality and custody when relevant.
    origin: str
    stock: dict
    finish: dict
    horizon: int
    reserve: dict = field(default_factory=dict)
    checkpoints: dict = field(default_factory=dict)  # absolute time -> required levels
    ceilings: dict = field(default_factory=dict)


def valid(values):
    return all(isinstance(k, str) and k and type(v) in (int, float)
               and isfinite(v) and v >= 0 for k, v in values.items())


def assess(demand, plan):
    """Evaluate a supplied path; never invent an exchange rate for incomparable objectives."""
    def reject(reason):
        return dict(status=reason, minutes=None)

    def clock(t):
        return type(t) is int and 0 <= t <= demand.horizon

    if not demand.origin or demand.origin != plan.origin or plan.admitted is not True:
        return reject('unbound_or_blocked')
    if (not clock(demand.horizon) or not (demand.finish or demand.checkpoints)
            or not all(clock(t) for t in demand.checkpoints)
            or not all(valid(d) for d in (demand.stock, demand.finish, demand.reserve,
                                          demand.ceilings, *demand.checkpoints.values()))):
        return reject('invalid_contract')
    stock = demand.stock.copy()
    keys = stock.keys()
    if any(not keys >= d.keys() for d in (demand.reserve, demand.finish, demand.ceilings,
                                           *demand.checkpoints.values())):
        return reject('unknown_stock')

    def safe():
        return (all(stock[k] >= demand.reserve.get(k, 0) for k in stock)
                and all(stock[k] <= cap for k, cap in demand.ceilings.items()))

    if not safe():
        return reject('invalid_start')
    seen, ledger, busy, minutes = set(), [], 0, 0
    for i, e in enumerate(plan.events):
        if not e.key or e.key in seen or e.verified is not True or type(e.passive) is not bool:
            return reject('duplicate_or_unverified')
        seen.add(e.key)
        if (not clock(e.start) or not clock(e.end) or e.end < e.start
                or e.latest is not None and (type(e.latest) is not int or e.end > e.latest)):
            return reject('missed_window')
        if not all(valid(d) and keys >= d.keys() for d in (e.spend, e.receive, e.requires)):
            return reject('unknown_or_invalid_effect')
        if not e.passive:
            if e.start < busy or e.end == e.start:
                return reject('actor_time_conflict')
            busy = e.end
            minutes += e.end - e.start
        # Finish existing work before new spending at the same instant.
        # Starts and instantaneous passive receipts follow causal input order.
        ledger.append((e.start, 1, i, 'start', e))
        if e.end > e.start:
            ledger.append((e.end, 0, i, 'end', e))
    for time, needed in demand.checkpoints.items():
        ledger.append((time, 2, 0, 'check', needed))
    for _, _, _, stage, e in sorted(ledger):
        if stage == 'check':
            if any(stock[k] < v for k, v in e.items()):
                return reject('missed_checkpoint')
            continue
        if stage == 'start':
            if any(stock[k] < v for k, v in e.requires.items()):
                return reject('prerequisite')
            for k, v in e.spend.items():
                stock[k] -= v
            if not safe():
                return reject('overdraw_or_reserved')
        if stage == 'end' or e.start == e.end:
            for k, v in e.receive.items():
                stock[k] += v
            if not safe():
                return reject('capacity')
    if any(stock[k] < v for k, v in demand.finish.items()):
        return reject('unfinished')
    return dict(status='met', minutes=minutes, remaining=stock)


def compare(demand, reference, proposal):
    """Positive = fewer occupied minutes for the same declared obligations, conditional on inputs."""
    a, b = assess(demand, reference), assess(demand, proposal)
    saved = a['minutes'] - b['minutes'] if a['status'] == b['status'] == 'met' else None
    delta = ({k: b['remaining'][k] - v for k, v in a['remaining'].items()
              if b['remaining'][k] != v} if saved is not None else None)
    return dict(reference=a['status'], proposal=b['status'], minutes_saved=saved,
                terminal_delta=delta)


def sensitivity(demand, branches):
    """Bounds over the supplied paired continuations, never an invented probability distribution."""
    if not branches:
        return dict(status='missing_continuations', bounds=None)
    results = {name: compare(demand, left, right) for name, (left, right) in branches.items()}
    values = [r['minutes_saved'] for r in results.values()]
    if None in values:
        return dict(status='incomplete_or_infeasible', bounds=None, branches=results)
    return dict(status='conditional', bounds=[min(values), max(values)], branches=results)
