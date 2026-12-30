"""Compare requested targets to later positions. No inference about causation."""
import math
from pathlib import Path
import re
import sys
import warnings
from collections import defaultdict


def intervals(path, *, timing=False):
    seen = {}
    for line in Path(path).read_text().splitlines():
        if "Role menu follow slot=" not in line:
            continue
        data = dict(re.findall(r"(\w+)=([^\s]+)", line))
        start, end = map(int, data["ticks"].split(","))
        # Exclude short tactic simulations, repeated calculations and duplicate
        # replays of the same interval. Only use one fixture per log.
        if start < 1080:
            continue
        if not 8 <= end - start <= 12:
            raise ValueError("Unexpected observation interval")
        slot = int(data["slot"])
        key = (slot, start, end, data["dir"], data["movement"])
        points = [tuple(map(float, data[k].split(","))) for k in ("start", "requested", "actual")]
        if any(len(p) != 2 or not (abs(p[0]) <= 45 and abs(p[1]) <= 60) for p in points):
            raise ValueError("Invalid coordinates")
        pivot = float(data["pivot"]) if "pivot" in data else None
        if pivot is not None and not abs(pivot) <= 60:
            raise ValueError("Invalid pivot")
        observable = (points, pivot, data.get("attack"))
        # FM can recalculate the restart after a half-time talk. Delay
        # emission until we know whether the endpoint was reproducible.
        if key in seen and seen[key] != observable:
            seen[key] = None
        else:
            seen[key] = observable
    for (slot, start, end, direction, movement), sample in seen.items():
        if sample is None:
            warnings.warn(f"Excluded conflicting {movement} samples for slot {slot} at {start}-{end}")
            continue
        points, pivot, attack = sample
        row = slot, movement, *points, pivot, attack == "True"
        yield (start, end, direction, row) if timing else row


def crossings(path):
    # The pivot is measured at the end of each interval. Require an exact
    # join to the last recorded endpoint on this flank. No interpolation.
    previous = {}
    for start, end, direction, row in intervals(path, timing=True):
        slot, action, before, target, after, pivot, attack = row
        key = slot, direction
        last = previous.pop(key, None)
        if not attack or pivot is None:
            continue
        previous[key] = end, after, pivot
        if last is None or last[:2] != (start, before) or action != "Underlap":
            continue
        if (before[1] < last[2] and after[1] > pivot and after[1] > before[1]
                and before[0] * after[0] > 0 and after[0] * target[0] > 0
                and abs(after[0]) < abs(before[0]) and math.dist(after, target) < math.dist(before, target)):
            yield slot, start, end, before, last[2], after, pivot


def evidence(path):
    results = defaultdict(list)
    for slot, action, before, target, after, _, _ in intervals(path):
        gain = math.dist(before, target) - math.dist(after, target)
        results[slot, action].append((gain, after[1]-before[1], abs(before[0])-abs(after[0])))
    return results


def attacking(path):
    # Count endpoints only while still attacking. A player ahead of the DM
    # at the end may have started ahead too. Never infer a pivot crossing.
    totals = defaultdict(lambda: [0, 0, 0])
    for slot, action, before, target, after, pivot, attack in intervals(path):
        if not attack or action not in ("Underlap", "OfferInPocket", "FarPostRun", "CutbackRun"):
            continue
        values = totals[slot, action]
        values[0] += 1
        values[1] += math.dist(after, target) <= 3
        values[2] += (pivot is not None and after[1] > pivot and after[1] > before[1]
                      and abs(after[0]) < abs(before[0]) and after[0] * target[0] > 0
                      and math.dist(after, target) < math.dist(before, target))
    return dict(totals)


def progression(path, *, repeat=False):
    # One fixture per launch. Compare positions at the same tick. Never
    # treat an unobserved pivot as halfway or a target as a completed run.
    totals = defaultdict(lambda: [0, 0, 0, 0])
    previous = {}
    for line in Path(path).read_text().splitlines():
        if "Role menu progress slot=" not in line:
            continue
        data = dict(re.findall(r"(\w+)=([^\s]+)", line))
        slot = int(data["slot"])
        width = float(data["halfWidth"])
        side = -1 if slot in (8, 64) else 1
        if repeat:
            # Compare adjacent four-second bins on one flank and in one
            # direction. Two observations do not prove continuous possession.
            key = slot, data["dir"]
            tick = int(data["tick"])
            last = previous.pop(key, None)
            if "pivot" not in data or data["movement"] not in ("Underlap", "Recycle", "WaitBehindWinger"):
                continue
            previous[key] = tick
            if last is None or tick // 16 != last // 16 + 1 or not 12 <= tick - last <= 20:
                continue
        counts = totals[slot, data["movement"]]
        counts[0] += 1
        if "pivot" not in data:
            continue
        counts[1] += 1
        for i, key in enumerate(("requested", "actual"), 2):
            x, y = map(float, data[key].split(","))
            counts[i] += width * .2 <= side * x < width * .6 and y > float(data["pivot"])
    return dict(totals)


if __name__ == "__main__":
    positions = progression(sys.argv[1])
    if positions:
        print("Middle third: Slot Movement Samples KnownPivot RequestedInsideAhead ActualInsideAhead")
        for key, totals in sorted(positions.items()):
            print(*key, *totals)
        print("Repeat observation 3-5 s later, excluding holds and missing pivot")
        for key, totals in sorted(progression(sys.argv[1], repeat=True).items()):
            print(*key, *totals)
    samples = evidence(sys.argv[1])
    print("Slot Action Samples Closer ForwardAndInward")
    for (slot, action), sample in sorted(samples.items()):
        print(slot, action, len(sample), sum(delta > 0 for delta, _, _ in sample),
              sum(f > 0 and i > 0 for _, f, i in sample))
    print("Slot Action StillAttacking Within3m CloserForwardInsideAheadOfDM")
    for (slot, action), counts in sorted(attacking(sys.argv[1]).items()):
        print(slot, action, *counts)
    for crossing in crossings(sys.argv[1]):
        print("Crossed observed DM line", *crossing)
