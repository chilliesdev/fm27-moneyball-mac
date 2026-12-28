"""Negative controls against real FM recordings. No synthetic coordinates are exported."""
import copy
import sys
from export import verify_personnel
from validate import capture,parse_jobs,read_samples

def check(job,frames):
    actual,data,outside=capture(job,frames)
    assert len(data)==198 and not outside
    def reject(candidate, readings,reason):
        try:capture(candidate,readings)
        except ValueError:return
        raise AssertionError(reason)
    reject(job,frames[:-1],"missing zone")
    reject(job,frames[:1]+frames[:-1],"duplicate zone")
    reject(job,[*frames,*frames],"repeated run appended")
    changed=copy.deepcopy(job)
    changed[1],changed[2]=changed[2],changed[1]
    reject(changed,frames,"different native order")
    changed=copy.deepcopy(job)
    changed[1],changed[2]=changed[1][:2]+changed[2][2:],changed[2][:2]+changed[1][2:]
    reject(changed,frames,"changed possession links")
    for field,label in enumerate(["index","player","opponent","position","role","x","y"]):
        sample=copy.deepcopy(frames)
        row=sample[0][7].split('/')
        row[field]='True' if field==2 else '0' if field in (1,3,4) else '100'
        sample[0][7]='/'.join(row)
        reject(job,sample,label)
    sample=copy.deepcopy(frames)
    sample[0][5]='87'
    reject(job,sample,"ball point")
    sample=copy.deepcopy(frames)
    sample[0][1]=sample[0][1].replace(str(actual[0][0])+'/',str(actual[1][0])+'/',1)
    reject(job,sample,"identity drift")
    swapped=copy.deepcopy(actual)
    swapped[2]=(actual[3][0],*actual[2][1:])
    swapped[3]=(actual[2][0],*actual[3][1:])
    try:verify_personnel([(actual,data,outside),(swapped,data,outside)])
    except ValueError:pass
    else:raise AssertionError("swapped player identities across valid setups")
    print('PASS one complete native capture and 15 rejection controls')

if __name__=='__main__':
    jobs=parse_jobs(sys.argv[1])
    recordings=read_samples(sys.argv[2])
    name=next(n for n in recordings if len(recordings[n])==36)
    check(jobs[name],recordings[name])
