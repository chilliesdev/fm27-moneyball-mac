"""Validate independent native FM readings. Reject stale frames and mismatched contexts."""
from collections import defaultdict
from pathlib import Path
import csv
import math
import sys

DUTIES = (7 << 21) | (3 << 25) | (1 << 34)
ZONES = [(x,y) for y in (-66,0,66) for x in (-66,0,66)]

def require(test, error):
    if not test:
        raise ValueError(error)

def parse_jobs(path):
    result={}
    for line in Path(path).read_text().splitlines():
        tag,raw,*_=line.split('\t')
        require(tag not in result,'duplicate job')
        result[tag]=list(tuple(map(int,r.split('/'))) for r in raw.split())
    return result

def read_samples(path):
    frames=defaultdict(list)
    with open(path) as f:
        for line in f:
            tag,*fields=line.rstrip().split('\t')
            frames[tag].append(fields)
    return frames

def capture(goal,frames,length=100.58):
    linked=goal[0][2]!=0
    require(len(goal)==11 and all(len(v)==4 for v in goal),'layout size')
    require(all(bool(v[2])==linked for v in goal),'mixed states')
    # A verified independent attacking state may include the defensive slots
    # for link validation. A zero role is never requested or emitted.
    full=linked and all(v[3] for v in goal)
    states=[True,False] if full else [True]
    require(len(frames)==18*len(states),'frame count')
    seen=set()
    assignments=None
    data={}
    for f in frames:
        require(len(f)==18,'row count')
        rep,layout,attack,x,y,bx,by,*players=f
        require(attack in ('True','False') and rep in ('0','1'),'round')
        ip=attack=='True'
        x,y=int(x),int(y)
        require(ip in states and (x,y) in ZONES and abs(float(bx)-x*75/200)<.001
                and abs(float(by)-y*length/200)<.001,'ball zone')
        key=rep,ip,x,y
        require(key not in seen,'duplicate frame')
        seen.add(key)
        actual=[tuple(map(int,r.split('/'))) for r in layout.split()]
        require(len(actual)==11 and len(set(r[0] for r in actual))==11 and all(r[0]>0 for r in actual),'player IDs')
        require(all(len(set(r[s] for r in actual))==11 for s in (1,3)),'duplicate position')
        if assignments is None:assignments=actual
        require(assignments==actual,'tactic changed')
        require([r[1] for r in actual]==[r[0] for r in goal],"source order")
        expected={v[0]:v for v in goal}
        for row in actual:
            want=expected.get(row[1])
            require(want and row[2]==want[1] and (not linked or row[3]==want[2]) and
                    (not want[3] or row[4]==want[3]),'wrong applied role or slot link')
        indices=set()
        for player in players:
            i,pid,opp,pos,mask,across,depth=player.split('/')
            i=int(i)
            require(i in range(11) and i not in indices and opp=='False','selection index')
            indices.add(i)
            row=actual[i]
            s=1 if ip else 3
            require(int(pid)==row[0] and int(pos)==row[s] and (int(mask)&~DUTIES)==row[s+1],
                    'projection differs from applied tactic')
            a,b=float(across),float(depth)
            require(math.isfinite(a) and math.isfinite(b),'nonfinite')
            k=(row[1],ip,x,y)
            require(k not in data or data[k]==(across,depth),'repeated readings differ')
            data[k]=across,depth
    require(len(data)==99*len(states),'incomplete grid')
    outside={key for key,(x,y) in data.items() if abs(float(x))>37.5 or abs(float(y))>length/2}
    return assignments,data,outside

def lines(goal,data):
    for row in goal:
        yield '\t'.join([*map(str,row),*[
            ','.join(data[row[0],ip,x,y]) if (row[0],ip,x,y) in data else '-'
            for ip in [True,False] for x,y in ZONES]])

if __name__=='__main__':
    jobs=parse_jobs(sys.argv[1])
    samples=read_samples(sys.argv[2])
    for tag,frames in samples.items():
        try:
            _,data,outside=capture(jobs[tag],frames,float(sys.argv[3]) if len(sys.argv)>3 else 100.58)
            print(tag,len(data),len(outside))
        except ValueError as error:
            print(tag,'REJECT',error)
