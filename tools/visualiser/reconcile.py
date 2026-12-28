"""Recount the two changed captures against the archived FM projections."""
import csv
from pathlib import Path
import subprocess
import sys

from audit import HEAD, report, rows
from jobs import mask, targets
from validate import parse_jobs, require

root = Path(sys.argv[1])
before = rows(root / 'auto-sources.tsv')
initial = rows(root / 'exact-clubs.tsv')
live = rows(root / 'auto-live.tsv')
fresh = rows(root / 'residual-sweep.tsv')
require(len(fresh) == 8 and all(row == live[k] for k, row in fresh.items()), 'fresh lineup drift')
goals = parse_jobs(root / 'auto-extended.tsv')
changed = {k.split('-', 1)[1] for k in parse_jobs(root / 'residual-start')
           if '-' in k and 'restore' not in k}
layouts = {tuple(goals[tag]) for tag in changed}
for snapshot in (before, live):
    require({tag for tag, _, plan in targets(snapshot.values()) if plan in layouts} == changed,
            'other affected lineup needs replay')
request = root / 'residual-affected.inputs'
result = root / 'residual-affected.marks'
keys = {}
with request.open('w') as f:
    for tag in sorted(changed):
        club, view = tag.split('-')
        key = club, view
        row = before[key]
        require(row == fresh[key] and row[21] == '100.58' and 'X' not in row[20], 'input drift')
        require(view in ('Previous', 'Report') and club not in keys, 'unexpected job')
        keys[club] = key
        roles = [(*mask(a, 0), *mask(b, 1)) for a, b in zip(row[12].split(), row[13].split())]
        require(roles == goals[tag], 'job mismatch')
        values = ['/'.join(map(str, (pid, *role))) for pid, role in zip(row[14].split(), roles)]
        print(club, ' '.join(values), sep='\t', end='\tPrevious\n' if view == 'Previous' else '\n', file=f)
subprocess.run(['dotnet','run','--project',str(Path(__file__).parent/'replay'),
                '--disable-build-servers','-p:NuGetAudit=false','-p:UseSharedCompilation=false',
                '--',str(request),str(root / 'exact-frames.tsv'),str(result)], check=True)
updated = {}
for line in result.read_text().splitlines():
    club, measured, data = line.split('\t')
    key = keys[club]
    row = before[key]
    points = 198 - data.count('-')
    print(key, measured, points)
    if measured == 'False':
        require(points == int(initial[key][9]), 'original baseline mismatch')
        continue
    require(len(data) == len(row[22]) and all(a == b or (a,b) == ('R','-')
            for a,b in zip(row[22],data)), 'unexpected mark change')
    marks = data.split()
    out = row.copy()
    out[9:12] = list(map(str, [points, data.count('S') + data.count('R'), data.count('R')]))
    out[15] = ' '.join(str(sum(s[i] != '-' for s in marks)) for i in range(18))
    out[17] = ' '.join(f"{9-s[:9].count('-')}/{9-s[9:].count('-')}" for s in marks)
    out[22] = data
    updated[key] = out
require(set(updated) == set(keys.values()), 'missing replay')
for original, source, output, label in ((initial,before,'fixed','clubs'),(live,live,'live-replay','live-change')):
    final = {**source, **updated}
    with (root / ('residual-' + output + '.tsv')).open('w') as f:
        writer = csv.writer(f, delimiter='\t')
        writer.writerow(HEAD)
        writer.writerows(final.values())
    report(original, final, root / ('residual-' + label + '.csv'))
