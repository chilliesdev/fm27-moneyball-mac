"""Vary the starting tactic for independent IP tests without requesting any unknown role."""
from validate import capture, parse_jobs, read_samples
import sys


def controls(jobs, recordings):
    paired = {k: v for k, v in jobs.items() if all(t[3] for t in v)}
    cases = {}
    for path in recordings:
        for name, frames in read_samples(path).items():
            if name in paired or name not in jobs:
                continue
            state, _, _ = capture(jobs[name], frames)
            cases.setdefault(name, set()).add(tuple(t[1:] for t in state))
    plans = {}
    for name, states in cases.items():
        if len(states) > 1:
            continue
        goal = jobs[name]
        current = next(iter(states))
        # Select a complete source with a different native defensive role in
        # an unresolved link. The next job sets only the known assignments.
        # The control's own readings must never enter the export.
        def priority(k):
            change = sum(any(t[2] == a[2] and t[3] != a[3] for t in paired[k])
                         for a, row in zip(current, goal) if not row[3])
            common = sum(t[0] == v[0] and t[2] == v[2] for t, v in zip(paired[k], goal))
            return change, common
        key = max(paired, key=priority)
        plans.setdefault(key, []).append(name)
    for i, (key, names) in enumerate(plans.items()):
        for n, name in enumerate(names):
            yield f'control-{i}-{n}', paired[key]
            yield name, jobs[name]


def lines(jobs, recordings):
    for name, rows in controls(jobs, recordings):
        yield name + '\t' + ' '.join('/'.join(map(str, t)) for t in rows)


if __name__ == '__main__':
    for line in lines(parse_jobs(sys.argv[1]), sys.argv[2:]):
        print(line)
