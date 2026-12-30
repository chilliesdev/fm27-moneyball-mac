using AdvancedInvertedWingBack;
using Slot = PlayingDataFlags.PositionMask;

namespace AiwbTrace;

internal static class PreviewTarget
{
    // The projection response is in metres from the centre. The raw request
    // uses percentages. Only adjust a confirmed AIWB on the manager's XI.
    internal static bool TryGet(ulong role, Slot slot, bool opponent, double width, double length,
        double ballDepth, Point original, double? pivot, out Point target, ReadOnlySpan<Point> teammates = default)
    {
        target = original;
        if (role != Fm27TrialRole.Key || opponent || !Role.Available(slot, true) ||
            !(width >= 45 && width <= 90 && length >= 90 && length <= 120 &&
              Math.Abs(ballDepth) <= length / 2 && Math.Abs(original.Across) <= width / 2 &&
              Math.Abs(original.Depth) <= length / 2 && Math.Abs(pivot ?? 0) <= length / 2))
            return false;
        int side = slot is Slot.DefenderLeft or Slot.WingBackLeft ? -1 : 1;
        if (ballDepth < -length / 6) return false; // retain FM's deep anchor
        bool final = ballDepth >= length / 6;
        double depth = final ? length / 2 - 18 : HalfSpace.Progression(length / 2, pivot ?? 0, ballDepth);
        target = HalfSpace.Separate(new(side * width / 5, depth), width, length, pivot ?? 0, teammates, true, final);
        return true;
    }
}
