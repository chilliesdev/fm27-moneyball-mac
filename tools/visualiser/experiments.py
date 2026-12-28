"""Compare isolated Visualiser interventions without averaging, rounding or filling any points."""
from collections import defaultdict
import csv
import math
from pathlib import Path
import sys
from export import export
from residual import MOD, RUNS
from validate import capture, read_samples, parse_jobs, require

TRIALS = [
    ('No change','start','repeat','balanced'),
    ('Mentality','repeat','attack','balanced'),
    ('Attacking width','balanced','wide','narrow'),
    ('Defensive line','narrow','higher','standard'),
    ('Centre-backs','standard','centres','back'),
    ('Wingers','back','wings','wingback'),
    ('Right wing-back width','piBase','piNarrow','piBack'),
]
ROUTE = {'viaHull':'425-Report','viaVilla':'425-Report','again':'425-Report',
         'villa1':'428-Previous','villaback':'428-Previous'}


def signatures(frames, rep):
    return sorted((ip,x,y,bx,by,sorted((p.split('/')[0],*p.split('/')[2:5]) for p in players))
                  for r,_,ip,x,y,bx,by,*players in frames if r == rep)


def delta(first, second):
    require(first.keys() == second.keys(), 'zone mismatch')
    changed = [k for k in first if first[k] != second[k]]
    distances = [math.dist(tuple(map(float,first[k])),tuple(map(float,second[k]))) for k in changed]
    return [len(changed),sum(k[1] for k in changed),sum(not k[1] for k in changed),
            sum(d >= .001 for d in distances),sum(d > 1 for d in distances),max(distances, default=0)]


def audit(root):
    original = parse_jobs(root/'residual-original')['restore']
    goals = parse_jobs(root/'auto-extended.tsv')
    context = defaultdict(dict)
    traits = {}
    for file in ['traits','context']:
        with (root/f'cause-{file}.tsv').open() as source:
            for tag, rep, key, value in csv.reader(source, delimiter='\t'):
                if file == 'traits':
                    require(traits.setdefault(key,value) == value, 'trait data changed')
                else:
                    require(key not in context[tag,rep], 'duplicate context')
                    context[tag,rep][key] = value
    values = {}
    samples = read_samples(root/'cause-all.raw')
    for tag, frames in samples.items():
        goal = goals[ROUTE[tag]] if tag in ROUTE else original
        rows, points, outside = capture(goal,frames)
        require(not outside and signatures(frames,'0') == signatures(frames,'1'), 'raw role drift')
        a,b = (context[tag,i].copy() for i in ('0','1'))
        require(float(b.pop('Clock'))-float(a.pop('Clock'))>=3 and a == b, 'context or delay')
        require(all(str(v[0]) in traits for v in rows), 'missing player traits')
        values[tag] = rows, points, a, signatures(frames,'0')
    print('Validated setups',len(values),'paired comparisons',len(values)*198)
    for mode,changed in [('ip','wide'),('oop','high'),('pi','standard'),('pi','narrow'),('retry','narrow')]:
        def controls(name):
            lines=(root/f'cause-{mode}-{name}.txt').read_text().splitlines()
            return sorted(s.split(') ',1)[1] for s in lines if ' layout-tile-interaction-button ' in s)
        a,b,c=map(controls,['default',changed,'reset'])
        require(a == c and len(a)==len(b)>0,'instructions not restored')
        diff=list(zip(sorted(set(a)-set(b)),sorted(set(b)-set(a))))
        print(mode,'instruction changes',diff)
        require(len(set(a)-set(b))==len(set(b)-set(a))==1,'multiple instruction changes')
    prior_context = defaultdict(dict)
    with (root/'residual-context.tsv').open() as source:
        for tag,rep,key,value in csv.reader(source, delimiter='\t'):
            if key!='Clock':
                require(prior_context[tag].setdefault(key,value)==value,'previous setup drift')
    def compare(name, first, second):
        a,x,c,s = values[first]
        b,y,d,t = values[second]
        require(s == t, 'different roles, duty, ball or order')
        changed = ' '.join(str(i) for i in range(11) if a[i] != b[i])
        fields = ' '.join(sorted(k for k in c.keys() | d.keys() if c.get(k) != d.get(k)))
        print(name, first, second, delta(x,y), 'indices',changed,'fields',fields)
        return [name, first, second,*delta(x,y),changed,fields]
    with (root/'cause-comparison.csv').open('w') as f:
        out=csv.writer(f)
        out.writerow(['Test','Reference','Compared','Different','IP','OOP','At least 1 mm','Over 1 m',
                      'Maximum distance m','Different player indices','Changed context fields'])
        for name,a,b,c in TRIALS:
            out.writerow(compare(name,a,b))
            out.writerow(compare(name+' restore',a,c))
        for old, current in [('base','start'),('0-428-Previous','villa1'),('1-425-Report','viaVilla')]:
            frames = read_samples(root/'residual-drift.raw')[old]
            goal = original if current=='start' else goals[ROUTE[current]]
            layout, points, outside = capture(goal, frames)
            require(not outside and layout == values[current][0], 'previous identity drift')
            values['prior-'+old] = layout,points,prior_context[old],signatures(frames,'0')
            out.writerow(compare('Reload','prior-'+old,current))
        for a,b in [('viaHull','viaVilla'),('viaHull','again'),('villa1','villaback'),('start','reset'),('start','end')]:
            out.writerow(compare('Rebuilt',a,b))
        for name,a,b in [('Screen size','end','size'),('Same instruction','size','individual'),
                         ('Wing-back standard','individual','playerwidth'),
                         ('Wing-back narrower','individual','playernarrow'),('Second reload','start','piBase')]:
            out.writerow(compare(name,a,b))
    runs = [root / ('auto-' + name + '.raw') for name in RUNS]
    runs.extend(sorted(root.glob('residual-valid-*.raw')))
    for tag, job in ROUTE.items():
        path=root/f'cause-valid-{tag}.raw'
        path.write_text(''.join(job+'\t'+'\t'.join(f)+'\n' for f in samples[tag]))
        runs.append(path)
    result = '\n'.join(export(root/'auto-extended.tsv',runs,root/'auto-inputs.tsv',root/'auto-control-jobs.tsv'))+'\n'
    require(result.encode()==(MOD/'PreparationCaptures.tsv').read_bytes(),'production measurements changed')
    print('Production TSV reproduced with all five additional ordered controls')


if __name__ == '__main__':
    audit(Path(sys.argv[1]))
