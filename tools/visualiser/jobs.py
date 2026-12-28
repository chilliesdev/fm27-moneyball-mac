"""Prepare distinct Visualiser requests from a live Match Preparation sweep."""
import csv
import re
import sys
from pathlib import Path

roles = Path("mod/FM27MoneyballButton/PreparationRoles.cs").read_text().split("Defend=new()")
codes = [{name:1<<int(n) for n,name in re.findall(r'\[(\d+)\]=new\("(.*?)"',part)} for part in roles]
positions = {k:1<<n for n,k in enumerate("GK _ DR DL DC WBR WBL DM MR ML MC AMR AML AMC ST".split()) if k!='_'}

def mask(pair, side):
    pos,role = pair.split('/')
    slot,_,suffix = pos.partition('-')
    return (positions[slot]+{'':0,'L':1<<20,'R':2<<20}[suffix], codes[side][role])

def targets(rows):
    for row in rows:
        club,view = row[0],row[4]
        assert row[2]==club and len(set(row[14].split()))==11
        flags = row[20].split()
        states = [row[12].split(),row[13].split()]
        assert len(states[0])==len(states[1])==len(flags)==11
        valid = [all('—' not in pair and flag[s]=='-' for pair,flag in zip(state,flags)) for s,state in enumerate(states)]
        if row[18]=='True':valid[1]=False
        applied = [tuple(mask(pair,s) for pair in state) if valid[s] else [(0,0)]*11 for s,state in enumerate(states)]
        if not valid[0]:raise ValueError("Missing attacking assignments")
        if not valid[1] and row[18]!='True':
            applied[1]=[(pos,role if flag[1]=='-' else 0)
                        for (pos,role),flag in zip((mask(pair,1) for pair in states[1]),flags)]
            assert len({p for p,_ in applied[1]})==11
        assert all(len(set(p for p,r in a))==11 for a,v in zip(applied,valid) if v)
        key = tuple(a+b for a,b in zip(*applied))
        yield club+'-'+view,int(row[9]),key

def jobs(rows):
    names={}
    for name,n,key in targets(rows):
        if n==198 or not any(any(k) for k in key):continue
        names.setdefault(key,[]).append(name)
    # Minimise UI operations. This order has no effect on the validation.
    last=set()
    for coupled in [True,False]:
        todo=[k for k in names if all(r[3] for r in k)==coupled]
        while todo:
            def changes(k):
                slots={(i,p,r) for t in k for i,(p,r) in enumerate((t[:2],t[2:])) if p}
                return slots
            k=min(todo,key=lambda k:len(changes(k)-last))
            todo.remove(k)
            last=changes(k)
            yield ','.join(names[k])+'\t'+' '.join('/'.join(map(str,v)) for v in k)

if __name__=='__main__':
    with open(sys.argv[1]) as f:
        data=list(csv.reader(f,delimiter='\t'))[1:]
    print(*jobs(data),sep='\n')
