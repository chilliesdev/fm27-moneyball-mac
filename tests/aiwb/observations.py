"""Compare requested targets to later positions. No inference about causation."""
import math
from pathlib import Path
import re
import sys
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
        if key in seen:
            if seen[key] != observable:
                raise ValueError("Two simulations for the same interval, separate the fixtures")
            continue
        seen[key] = observable
        row = slot, data["movement"], *points, pivot, data.get("attack") == "True"
        yield (start, end, data["dir"], row) if timing else row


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


if __name__ == "__main__":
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
