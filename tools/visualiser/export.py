"""Export only raw points that agree across repeated, validated native setups."""
import argparse
import csv
from pathlib import Path
from validate import parse_jobs, read_samples, capture, lines, require
from jobs import targets, mask


def verify_personnel(records):
    # The same formation and role masks produced different points after
    # swapping two players. Never count swapped XIs as repeat controls.
    selections = {tuple(row[0] for row in state) for state, _, _ in records}
    require(len(selections) == 1, 'test player identity or selection order changed')


def inputs(path, jobs):
    with open(path) as source:
        rows = list(csv.reader(source, delimiter='\t'))[1:]
    expected = {}
    for (name, count, goal), row in zip(targets(rows), rows):
        if count == 198:
            continue
        # Keep the raw rejected role as a key only. The driver never sets it.
        layout = tuple((a, b, c, d if d or not c else '!' + str(mask(oop, 1)[1]))
                       for (a, b, c, d), oop in zip(goal, row[13].split()))
        expected[name] = (goal, layout)
    result = {}
    for name, goal in jobs.items():
        layouts = set()
        for subject in name.split(','):
            want, key = expected.pop(subject)
            require(want == tuple(goal), 'changed source assignments')
            layouts.add(key)
        require(len(layouts) == 1, 'different conflict masks')
        result[name] = layouts.pop()
    require(not expected, 'missing source jobs')
    return result


def export(job_file, paths, source, controls=None):
    jobs = parse_jobs(job_file)
    keys = inputs(source, jobs)
    aliases = {}
    if controls:
        for name, layout in parse_jobs(controls).items():
            if name.startswith('control-'):
                aliases[name] = next(k for k in jobs if jobs[k] == layout)
    groups = {}
    requested = set()
    for path in paths:
        for tag, frames in read_samples(path).items():
            name = aliases.get(tag, tag)
            layout = jobs[name]
            length = None
            for frame in frames:
                if frame[4] == '0':
                    continue
                candidate = [n for n in (100.58, 105)
                             if abs(float(frame[6]) - int(frame[4]) * n / 200) < .001]
                require(len(candidate) == 1, 'pitch dimensions')
                require(length in (None, candidate[0]), 'mixed pitch sizes')
                length = candidate[0]
            require(length is not None, 'no pitch')
            result = capture(layout, frames, length)
            if tag == name:
                requested.add((length, name))
            groups.setdefault((length, name), []).append(result)
    require(all((100.58, name) in requested for name in jobs), 'missing standard runs')
    for length, name in sorted(groups.keys() - requested):
        print("Excluded control-only dimensions", length, name)
    for length, name in sorted(requested):
        records = groups[length, name]
        layout = jobs[name]
        paired = all(v[3] for v in layout)
        kind = 'PAIR' if paired else ('IP-LINKS' if layout[0][2] else 'IP')
        # Each record must already contain two complete reads of one setup.
        # Check a further setup after changing away and back as well.
        require(len(records) >= 2, 'no independent repeat for ' + name)
        verify_personnel(records)
        contexts = {tuple(r[1:] for r in state) for state, _, _ in records}
        if not paired and len(contexts) < 2:
            print('Unproved independence', length, name)
            continue
        selected = dict(records[0][1])
        for state, points, outside in records:
            selected = {k: v for k, v in selected.items() if k not in outside and points[k] == v}
        print(kind, length, name, 'readings', len(records) * 2,
              'contexts', len(contexts), 'retained', len(selected))
        # Even a completely disputed layout must block lower-specificity reuse.
        yield f'27.2.1.2536568\t{length}\t{kind}'
        yield from lines(keys[name], selected)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('jobs', type=Path)
    parser.add_argument('output', type=Path)
    parser.add_argument('runs', nargs='+', type=Path)
    parser.add_argument('--source', required=True, type=Path)
    parser.add_argument('--controls', type=Path)
    args = parser.parse_args()
    result = list(export(args.jobs, args.runs, args.source, args.controls))
    require(result, 'no recordings')
    args.output.write_text('\n'.join(result) + '\n')
