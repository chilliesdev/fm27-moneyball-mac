"""Reconcile unavailable grid points with the original captures and FM binding data."""
import csv
import itertools
import math
import sys
from collections import Counter, defaultdict
from pathlib import Path

from audit import rows
from export import export
from jobs import mask
from validate import capture, parse_jobs, read_samples, DUTIES, ZONES, require

MOD = Path(__file__).resolve().parent / 'replay'
RUNS = 'pairs repeat single reverse long long-repeat context long-context new new-repeat'.split()


def measurements(root, updated=False):
    jobs_path = root / 'auto-extended.tsv'
    controls = root / 'auto-control-jobs.tsv'
    runs = {name: root / ('auto-' + name + '.raw') for name in RUNS}
    if updated:
        runs.update({p.stem: p for p in sorted(root.glob('residual-valid-*.raw'))})
    jobs = parse_jobs(jobs_path)
    # Validate samples before diagnosing gaps. Compare the actual shipped bytes as well.
    payload = '\n'.join(export(jobs_path, runs.values(), root / 'auto-inputs.tsv', controls)) + '\n'
    expected = MOD / 'PreparationCaptures.tsv' if updated else root / 'auto-catalogue.tsv'
    require(payload.encode() == expected.read_bytes(), 'different export')
    aliases = {tag: next(n for n in jobs if jobs[n] == layout)
               for tag, layout in parse_jobs(controls).items()}
    points = defaultdict(list)
    states = defaultdict(list)
    for name, file in runs.items():
        length = '105' if name.startswith('long') else '100.58'
        for tag, frames in read_samples(file).items():
            job = aliases.get(tag, tag)
            state, data, outside = capture(jobs[job], frames, float(length))
            require(not outside, 'unexpected off-pitch coordinates')
            raw = sorted((ip, x, y, bx, by, sorted(t.split('/')[:5] for t in players))
                         for rep, _, ip, x, y, bx, by, *players in frames if rep == '0')
            states[job, length].append((name, state, raw, data))
            for (slot, attack, x, y), xy in data.items():
                points[job, length, slot, attack, x, y].append((name + '/' + tag, xy))
    drift = Counter()
    for (job, length), runs in sorted(states.items()):
        samples = {r[0]:r[1:] for r in runs if r[0] in ('pairs', 'repeat')}
        if len(samples) != 2:
            continue
        first, second = samples['pairs'], samples['repeat']
        require(first[0] == second[0], 'selection or link drift')
        require(first[1] == second[1], 'raw duties, role, identity or ball drift')
        drift['paired setups'] += 1
        drift['all original points'] += len(first[2])
        drift['different'] += sum(p != second[2][k] for k,p in first[2].items())
        drift['setups with differences'] += first[2] != second[2]
    print('Main runs', drift)
    return jobs, points, states


def legacy():
    lines = (MOD / 'PreparationZones.tsv').read_text().splitlines()
    tracks = [v.split('\t')[1:] for v in lines if v.startswith('XY')]
    groups = defaultdict(list)
    for veto, records in [(False, lines), (True, (MOD / 'PreparationConflicts.tsv').read_text().splitlines())]:
        for line in records:
            if not line.startswith('OOP'):
                continue
            _, labels, *ids = line.split('\t')
            pairs = labels.split()
            links = frozenset(zip(slots(pairs[:11]), slots(pairs[11:])))
            for label, index in zip(pairs[11:], ids):
                for key in [frozenset(pairs[11:]), frozenset(slots(pairs[11:]))]:
                    for mapping in [links, None]:
                        groups[key, mapping, label].append((veto, int(index)))
    return groups, tracks


def slots(values):
    return [v.split('/')[0] for v in values]


def defensive_reason(row, label, zone, groups, tracks):
    if row[21] != '100.58':
        return 'different pitch from legacy catalogue'
    labels = row[13].split()
    shape = slots(labels)
    links = frozenset(zip(slots(row[12].split()), shape))
    choices = next((groups[key, pair, label] for key in [frozenset(labels), frozenset(shape)]
                    for pair in [links, None] if (key, pair, label) in groups), [])
    if any(veto and index & (1 << zone) for veto, index in choices):
        return 'prior veto'
    readings = {tracks[index][zone] for veto, index in choices if not veto}
    if not readings:
        return 'no legacy role track'
    if len(readings) > 1:
        return 'legacy disagreement'
    return 'incompatible live formation'


def alternative_frames(root):
    by_zone = defaultdict(list)
    with (root / 'exact-frames.tsv').open() as source:
        for method, club, attack, phase, lane, length, width, raw in csv.reader(source, delimiter='\t'):
            if attack != 'False' or width != '75':
                continue
            values = [tuple(map(int, field.split('/')[:4])) for field in raw.split()]
            by_zone[club, length, 8-int(phase)*3-int(lane)].append(values)
    return by_zone


def audit(root, destination, updated=False):
    data = rows(root / ('residual-fixed.tsv' if updated else 'auto-sources.tsv'))
    jobs, points, states = measurements(root, updated)
    aliases = {t: name for name in jobs for t in name.split(',')}
    groups, tracks = legacy()
    alternate = alternative_frames(root)
    result = []
    for (club, view), row in data.items():
        name = aliases.get(club + '-' + view)
        length = row[21]
        for i, (pid, flags, marks) in enumerate(zip(row[14].split(), row[20].split(), row[22].split())):
            for n, mark in enumerate(marks):
                side = int(n >= 9)
                active = row[12+side].split()[i]
                if mark != '-' or flags[side] == 'X' or '—' in active:
                    continue
                require(name and (name, length) in states, 'unattempted context')
                ip = side == 0
                zone = n if ip else 17-n
                x, y = ZONES[zone]
                goal = jobs[name]
                pos, role = mask(active, side)
                require((pos, role) == goal[i][side*2:side*2+2], 'assignment')
                samples = points[name, length, goal[i][0], ip, x, y]
                unique = {xy for _, xy in samples}
                delta = ''
                evidence = ''
                if samples:
                    require(len(unique) > 1, 'stable point unused')
                    cause = 'Repeated readings disagree'
                    detail = 'Paired' if all(t[3] for t in goal) else 'Independent attacking state'
                    delta = max(math.dist(tuple(map(float, a)), tuple(map(float, b)))
                                for a, b in itertools.combinations(unique, 2))
                    evidence = ' | '.join(key + '=' + ','.join(xy) for key, xy in samples)
                else:
                    require(view == 'Projected' and side and any(not a[3] for a in goal),
                            'eligible state not attempted')
                    cause = 'Other defensive assignments rejected'
                    detail = defensive_reason(row, active, zone, groups, tracks)
                    shape = {t[2] for t in goal}
                    candidates = alternate[club, length, zone]
                    require(candidates, 'missing raw projection')
                    hits = [v for v in candidates if any(t[2] == pos and (t[3] & ~DUTIES) == role for t in v)]
                    require(all(shape != {t[2] for t in v} for v in hits), 'unused live match')
                    evidence = 'Different formation' if hits else 'No live slot and role match'
                    require(not any(l == length and all(p[3] for p in jobs[t]) and
                                    all(p[0] == a[0] and p[2] == a[2] and (not a[3] or p[3] == a[3])
                                        for p, a in zip(jobs[t], goal)) for t, l in states),
                            'matching ordered defensive control needs review')
                result.append([club, row[3], view, pid, i, active, 'OOP' if side else 'IP', length,
                               x, y, cause, detail, len(unique), delta, evidence])
    with destination.open('w') as target:
        writer = csv.writer(target)
        writer.writerow(['Club ID','Club','Source','Player ID','Row','Slot/role','State','Length','Ball X',
                         'Ball Y','Cause','Detail','Unique points','Spread metres','Evidence'])
        writer.writerows(result)
    print('Total', len(result))
    for index in (10, 11):
        print(Counter(v[index] for v in result))
    print(Counter((v[2], v[6]) for v in result))
    print('Independent active state blocked', Counter(v[14] for v in result if not v[12]))
    print('Different values below 1 mm', sum(v[12] and v[13] < .001 for v in result))
    print('Over one metre', sum(v[12] and v[13] > 1 for v in result))
    print('Exact dimensions', Counter(v[7] for v in result))


if __name__ == '__main__':
    audit(Path(sys.argv[1]), Path(sys.argv[2]), '--updated' in sys.argv[3:])
