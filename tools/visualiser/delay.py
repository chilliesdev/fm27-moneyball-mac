"""Validate delayed controls, rebuild the amended catalogue and check every withdrawal."""
from pathlib import Path
import csv
import sys

from export import export
from residual import RUNS, MOD
from validate import capture, parse_jobs, read_samples, require


def bindings(frames, rep):
    return sorted((ip,x,y,bx,by,layout,sorted(t.split('/')[:5] for t in players))
                  for r,layout,ip,x,y,bx,by,*players in frames if r == rep)


def verify(root):
    jobs = root / 'auto-extended.tsv'
    original = parse_jobs(jobs)
    restore = parse_jobs(root / 'residual-original')['restore']
    context = []
    with (root / 'residual-context.tsv').open() as f:
        for tag, rep, field, value in csv.reader(f, delimiter='\t'):
            if field == 'Clock':
                context.append((tag, rep, float(value), {}))
            name, rid, _, fields = context[-1]
            require((name, rid) == (tag, rep) and field not in fields, 'late or duplicate field')
            if field != 'Clock':
                fields[field] = value
    required = {'Size','Mentality','MentalityString','TacticalIntensity','TacticalStyle',
                'TacticWidth','TacticalPositionsCombined'}
    reference = {}
    files = [root / ('auto-' + name + '.raw') for name in RUNS]
    prior = [read_samples(root / f'auto-{run}.raw') for run in ('pairs','repeat','reverse')]
    total = 0
    for run, source in [('drift','start'), ('after','batch')]:
        plans = parse_jobs(root / ('residual-' + source))
        groups = read_samples(root / ('residual-' + run + '.raw'))
        require(list(plans) == list(groups), 'incomplete batch')
        for tag, frames in groups.items():
            key = tag.split('-',1)[1] if '-' in tag else 'restore'
            require(plans[tag] == (restore if key == 'restore' else original[key]), 'layout drift')
            state, points, outside = capture(plans[tag], frames)
            require(not outside, 'out of bounds')
            first, second = context[:2]
            del context[:2]
            require(first[:2] == (tag, '0') and second[:2] == (tag, '1'), 'trace order')
            delay = second[2] - first[2]
            require(delay >= 3 and required <= first[3].keys() and first[3] == second[3], 'trace drift')
            require(first[3]['Size'].endswith(' 100.58x75'), 'pitch drift')
            current = state, first[3], points
            require(reference.setdefault(key, current) == current, 'same-session difference')
            total += len(points)
            print(run, tag, round(delay,4), len(points), 'identical')
            if key == 'restore':
                continue
            samples = [run[key] for run in prior if key in run] + [frames]
            require(all(bindings(f, rep) == bindings(frames, '0') for f in samples for rep in ('0','1')),
                    'selection, identity, raw role, link or ball changed between runs')
            path = root / f'residual-valid-{run}-{tag}.raw'
            path.write_text(''.join(key + '\t' + '\t'.join(row) + '\n' for row in frames))
            files.append(path)
    require(not context and total == 1782, 'missing control')
    print('Delayed comparisons', total)
    payload = '\n'.join(export(jobs, files, root / 'auto-inputs.tsv', root / 'auto-control-jobs.tsv')) + '\n'
    old = (root / 'auto-catalogue.tsv').read_text().split()
    new = payload.split()
    diff = [b for a,b in zip(old,new) if a != b]
    require(len(old) == len(new) and diff == ['-'] * 118, 'unexpected change')
    require(payload.encode() == (MOD / 'PreparationCaptures.tsv').read_bytes(), 'different production export')
    print('Verified production catalogue. Withdrawn',len(diff))


if __name__ == '__main__':
    verify(Path(sys.argv[1]))
