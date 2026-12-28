"""Drive the isolated FM host. Never send a tactic to a normal FM session."""
import argparse
from pathlib import Path
import time
from controls import lines as make_controls
from validate import parse_jobs, read_samples, capture, require

ROOT = Path('/private/tmp/mb-prep-9e6f/auto44')


def execute(root, name, requests, first_running=False):
    output = root / (name + '.raw')
    if output.exists():
        raise ValueError('refusing to overwrite ' + str(output))
    if not first_running:
        for pending in ['samples', 'request', 'command']:
            require(not (root / pending).exists(), 'busy or unarchived ' + pending)
        (root / 'batch').write_text('\n'.join(requests) + '\n')
        (root / 'command').write_text('run\n')
        (root / 'command').rename(root / 'request')
    start = time.monotonic()
    while time.monotonic() - start < 45 * len(requests) + 30:
        time.sleep(1)
        status = (root / 'results').read_text().splitlines()[-1:]
        if status == ['DONE'] and (root / 'samples').exists():
            break
    else:
        raise TimeoutError(name)
    (root / 'samples').rename(output)
    jobs = parse_jobs(root / 'batch')
    require((root / 'batch').read_text().splitlines() == requests, 'unexpected job list')
    received = read_samples(output)
    require(jobs.keys() == received.keys(), f'{name} missing or unexpected {jobs.keys() ^ received.keys()}')
    for tag, frames in received.items():
        _, points, outside = capture(jobs[tag], frames, 105 if name.startswith('long') else 100.58)
        print(name, tag, len(points), 'out of bounds', len(outside), flush=True)


def batches(rows, long_subjects=()):
    pairs = [r for r in rows if all(v.split('/')[3] != '0' for v in r.split('\t')[1].split())]
    partial = [r for r in rows if r not in pairs]
    long = [r + '\t105' for r in rows if any(t.split('-')[0] in long_subjects
                                            for t in r.split('\t')[0].split(','))]
    if pairs:
        yield 'pairs', pairs
    if long:
        yield 'long', long
    if partial:
        yield 'single', partial
        yield 'reverse', pairs[:1] + partial[::-1]
    if long:
        yield 'long-repeat', long[::-1]


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('jobs', type=Path)
    parser.add_argument('--long-subjects', nargs='*', default=[])
    parser.add_argument('--restore', type=Path, help='Original 11 assignments in job format')
    parser.add_argument('--resume', action='store_true', help='Wait for the first active batch')
    args = parser.parse_args()
    require((ROOT / 'guard.sb').is_file(), 'test guard missing')
    parse_jobs(args.jobs)
    for i, (name, rows) in enumerate(batches(args.jobs.read_text().splitlines(), args.long_subjects)):
        execute(ROOT, name, rows, i == 0 and args.resume)
    if (ROOT / 'pairs.raw').exists():
        full = [r for r in args.jobs.read_text().splitlines()
                if all(v.split('/')[3] != '0' for v in r.split('\t')[1].split())]
        execute(ROOT, 'repeat', full[::-1])
    if (ROOT / 'single.raw').exists():
        checks = list(make_controls(parse_jobs(args.jobs), [ROOT / 'single.raw', ROOT / 'reverse.raw']))
        (ROOT / 'control-jobs').write_text(''.join(r + '\n' for r in checks))
        if checks:
            execute(ROOT, 'context', checks)
            extra = []
            for i in range(1, len(checks), 2):
                if any(t.split('-')[0] in args.long_subjects for t in checks[i].split('\t')[0].split(',')):
                    extra.extend(r + '\t105' for r in checks[i-1:i+1])
            if extra:
                execute(ROOT, 'long-context', extra)
    if args.restore:
        execute(ROOT, 'reset', args.restore.read_text().splitlines())
