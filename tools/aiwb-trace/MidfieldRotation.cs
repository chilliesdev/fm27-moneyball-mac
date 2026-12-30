using AdvancedInvertedWingBack;
using Slot = PlayingDataFlags.PositionMask;
using static System.Runtime.InteropServices.Marshal;

namespace AiwbTrace;

// One central M(C) or AM(C) balances one inverting back.
// Retain FM's depth, so the player's role still determines forward runs.
internal static class MidfieldRotation
{
    private const Slot Central = Slot.MidfielderCentre | Slot.AttackingMidfielderCentre;
    internal static bool InCentralGroup(Slot slot) => (slot & Central) != 0;
    internal static bool CanRotate(Slot slot) => slot is Slot.MidfielderCentre or Slot.AttackingMidfielderCentre;

    internal static bool TryGet(Slot back, double width, double length, double ballDepth, Point original,
        ReadOnlySpan<Point> others, bool preview, out Point target)
    {
        target = original;
        if (!Role.Available(back, true) || !(width is >= 45 and <= 90 && length is >= 90 and <= 120 &&
            ballDepth >= -length / 6 && ballDepth <= length / 2 && Math.Abs(original.Across) <= width / 2 &&
            Math.Abs(original.Depth) <= length / 2)) return false;

        foreach (var p in others)
            if (!double.IsFinite(p.Across) || !double.IsFinite(p.Depth)) return false;

        int side = back is Slot.DefenderRight or Slot.WingBackRight ? -1 : 1;
        // Prefer the lane centre. Try either edge before staying with FM.
        double dx = preview ? width * .16 : 4, dy = preview ? length * .06 : 5;
        double best = double.PositiveInfinity;
        for (int i = -1; i < others.Length * 2; i++)
        {
            double x = i < 0 ? side * width / 5 :
                others[i / 2].Across + (i % 2 == 0 ? 1 : -1) * (dx + .001);
            double cost = Math.Abs(x - side * width / 5);
            if (cost >= best || cost >= width / 10) continue;
            bool free = true;
            foreach (var p in others)
                if (Math.Abs(p.Across - x) < dx && Math.Abs(p.Depth - original.Depth) < dy)
                {
                    free = false;
                    break;
                }
            if (!free) continue;
            target = new(x, original.Depth);
            best = cost;
            if (cost == 0) break;
        }
        return double.IsFinite(best);
    }

    internal static MatchVector Match(nint player, nint team, nint holder, int direction, float w, float h,
        Point ball, MatchVector stock)
    {
        if (holder == player || direction is not (1 or -1) || !(w is >= 22.5f and <= 45 && h is >= 45 and <= 60 &&
            Math.Abs(ball.Across) <= w && ball.Depth >= -h / 3 && ball.Depth <= h)) return stock;
        int count = ReadByte(team, 0x746);
        if (count is < 2 or > 32 || ReadInt32(team, 0x730) != 0) return stock;
        Span<Point> others = stackalloc Point[10];
        int used = 0;
        bool found = false;
        Slot back = Slot.None;
        for (int i = 0; i < count; i++)
        {
            var other = ReadIntPtr(team, 0x140 + i * IntPtr.Size);
            if (other == IntPtr.Zero || ReadByte(other, 0x23dd) >= 128 || ReadIntPtr(other, 0x288) != team) continue;
            var pos = (Slot)ReadInt32(other, 0x1268);
            if (other == player)
            {
                if (!CanRotate(pos) || found) return stock;
                found = true;
                if (holder == 0 && At(other).Distance(ball) <= 1.5) return stock;
                continue;
            }
            if (InCentralGroup(pos) || used == others.Length) return stock;
            if (ReadInt32(other, 0x22c8) == Fm27TrialRole.MatchId &&
                Fm27TrialRole.KeepSelection(pos, (ulong)ReadInt64(other, 0x12a8)))
            {
                if (back != Slot.None) return stock;
                back = pos;
            }
            others[used++] = At(other);
        }
        if (!found || back == Slot.None) return stock;
        var original = new Point(stock.Across * direction, stock.Depth * direction);
        return TryGet(back, 2*w, 2*h, ball.Depth, original, others[..used], false, out var target)
            ? stock.With((float)target.Across * direction, stock.Depth) : stock;

        Point At(nint p) => new(BitConverter.Int32BitsToSingle(ReadInt32(p, 0x140)) * direction,
                                BitConverter.Int32BitsToSingle(ReadInt32(p, 0x144)) * direction);
    }
}
