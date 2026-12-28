"""Hold the original fixture reports fixed if FM changes a prediction between audits."""
from audit import rows, HEAD
from jobs import mask
from validate import require
from pathlib import Path
import csv
import subprocess
import sys

baseline, live, frames, out = map(Path, sys.argv[1:])
before, after = rows(baseline), rows(live)
require(before.keys() == after.keys(), 'source set changed')
changed = {}
for key, row in after.items():
    old = before[key]
    if row[12:15] == old[12:15]:
        continue
    require(key[1] == 'Report' and row[1:5] == old[1:5] and row[19] == old[19] and 'X' not in old[20],
            'cannot replay this change')
    changed[key[0]] = ['/'.join(map(str, (pid, *mask(ip, 0), *mask(oop, 1))))
                       for pid, ip, oop in zip(old[14].split(), old[12].split(), old[13].split())]
if changed:
    request = out.with_suffix('.inputs')
    result = out.with_suffix('.marks')
    request.write_text(''.join(k+'\t'+' '.join(v)+'\n' for k,v in changed.items()))
    subprocess.run(['dotnet','run','--project',str(Path(__file__).parent/'replay'),
                    '--disable-build-servers','-p:NuGetAudit=false','-p:UseSharedCompilation=false',
                    '--',str(request),str(frames),str(result)], check=True)
    for line in result.read_text().splitlines():
        club, measured, data = line.split('\t')
        old = before[club, 'Report']
        marks = data.split()
        points = 198-data.count('-')
        print(old[3], 'replay with new catalogue' if measured=='True' else 'replay of baseline', points)
        if measured == 'False':
            require(points == int(old[9]), 'baseline mismatch')
            continue
        r = old[:21] + ['100.58', data]
        r[9:12] = list(map(str,[points, data.count('S') + data.count('R'), data.count('R')]))
        r[15] = ' '.join(str(sum(s[i] != '-' for s in marks)) for i in range(18))
        r[17] = ' '.join(f"{9-s[:9].count('-')}/{9-s[9:].count('-')}" for s in marks)
        after[club, 'Report'] = r
with out.open('w') as f:
    writer=csv.writer(f,delimiter='\t')
    writer.writerow(HEAD)
    writer.writerows(after.values())
