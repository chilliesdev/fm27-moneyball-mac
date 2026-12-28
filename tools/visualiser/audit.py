"""Compare two reader sweeps with a fixed denominator and all missing positions exposed."""
import csv
from pathlib import Path
from collections import Counter
import sys

VIEWS=('Report','Projected','Previous','Visualiser')
HEAD=('Subject','Fixture date','Opponent ID','Club','View','Source','Unused','Formation','Players',
      'Zone points','Matched or recorded','Recorded','IP slot and role','OOP slot and role','Player IDs',
      'IP then OOP zones','Roles IP/OOP','Zone points per player IP/OOP','No OOP record','Report requester',
      'Slot menu conflicts IP then OOP','Pitch length','P person S slot R recorded - missing per player IP then OOP')

def rows(path):
    with open(path) as f:
        data=[r for r in csv.reader(f,delimiter='\t') if r and r[0]!='Subject']
    index={(r[2],r[4]):r for r in data}
    assert len(index)==len(data)
    return index

def report(before,after,out):
    assert before.keys()==after.keys(),(before.keys()-after.keys(),after.keys()-before.keys())
    counts={k:Counter() for k in VIEWS}
    table=[['Club','Team ID','Formation','View','Before','Verified','Change','IP','OOP','Direct',
            'Live slot','Recorded','No assignment','Conflict','Other unverified','Pitch']]
    for key,row in sorted(after.items(),key=lambda it:(it[1][3],VIEWS.index(it[1][4]))):
        old=before[key]
        assert row[:6]==old[:6] and row[7:9]==old[7:9] and row[12:15]==old[12:15] and row[18:21]==old[18:21],key
        assert int(row[8])==len(set(row[14].split()))==11
        c=Counter()
        marks=row[22].split()
        assert len(marks)==11 and all(len(k)==18 and set(k)<=set('PSR-') for k in marks)
        c.update(''.join(marks))
        n=c['R']+c['S']+c['P']
        assert n==int(row[9])==sum(map(int,row[15].split())) and c['R']==int(row[11]) and c['R']+c['S']==int(row[10])
        assert [sum(s[i]!='-' for s in marks) for i in range(18)]==list(map(int,row[15].split()))
        for flags,roles,s,player_counts in zip(row[20].split(),row[16].split(),marks,row[17].split()):
            for i,role in enumerate(roles.split('/')):
                missing=s[i*9:i*9+9].count('-')
                assert 9-missing==int(player_counts.split('/')[i])
                if flags[i]=='X':
                    assert missing==9
                    c['conflict']+=missing
                elif role=='—':
                    assert missing==9
                    c['unknown']+=missing
                else:c['other']+=missing
                c['IP' if i==0 else 'OOP']+=9-missing
        assert c['unknown']+c['conflict']+c['other']==198-n
        c['before']=int(old[9]);c['total']=n;c['complete']=int(n==198)
        c['rows']=1
        counts[key[1]].update(c)
        table.append([row[3],key[0],after[key[0],'Report'][7],key[1],c['before'],n,n-c['before'],
            c['IP'],c['OOP'],c['P'],c['S'],c['R'],c['unknown'],c['conflict'],c['other'],row[21]])
    with open(out,'w') as f:csv.writer(f).writerows(table)
    for name,c in [*counts.items(),('All',sum(counts.values(),Counter()))]:
        print(name,c['total'],'/',c['rows']*198,'gain',c['total']-c['before'],dict(c))
    print('Regressions',[(r[0],r[3],r[6]) for r in table[1:] if r[6]<0])

if __name__=='__main__':
    a,b=map(rows,sys.argv[1:3])
    report(a,b,sys.argv[3])
    if len(sys.argv)>4:
        with open(sys.argv[4],'w') as f:
            writer=csv.writer(f,delimiter='\t')
            writer.writerow(HEAD)
            writer.writerows(b.values())
