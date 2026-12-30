using AdvancedInvertedWingBack;
using FM.UI;
using Slot = PlayingDataFlags.PositionMask;
using static System.Runtime.InteropServices.Marshal;

namespace AiwbTrace;

// Read only the active team list from this call. Never keep a match pointer.
internal static class MatchSpacing
{
    private static float ReadFloat(IntPtr address, int offset) =>
        BitConverter.Int32BitsToSingle(ReadInt32(address, offset));

    public static Slot Resolve(IntPtr player, IntPtr team, Slot slot, Slot native, Slot target,
                               int direction, float halfWidth, float halfLength)
    {
        if (target == native || !float.IsFinite(halfWidth) || halfWidth is < 22.5f or > 45f ||
            ReadInt32(team, 0x730) != 0) return target;
        var input = new PlayInput(0, slot, direction, halfWidth, halfLength, true, native, default, default,
            default, -1, false, 0, null, default, null, false, false, false);
        if (!ReadShape(player, team, 0, ref input)) return target;
        // Stagger within the half-space. Never demote the runner to the
        // DM line just because a midfielder is in the same channel.
        if ((target & Slot.AttackingMidfielderCentre) == 0) return target;
        if ((input.Wing is Point wing && wing.Depth > input.Pivot) ||
            (input.Midfield is Point mid && mid.Depth >= halfLength - 21))
            return (target & ~Slot.AttackingMidfielderCentre) | Slot.MidfielderCentre;
        return target;
    }

    internal static bool ReadShape(nint player, nint team, nint holder, ref PlayInput f)
        => ReadShape(player, team, holder, ref f, default, out _);

    internal static bool ReadShape(nint player, nint team, nint holder, ref PlayInput f,
        Span<Point> teammates, out int recorded)
    {
        recorded = 0;
        int count = ReadByte(team, 0x746);
        // FM walks the squad array and filters inactive entries by signed
        // player index. Only the number of active players is capped at 11.
        if (count is < 2 or > 32) return false;
        int playing = 0;
        bool left = f.Slot is Slot.DefenderLeft or Slot.WingBackLeft;
        var wingMask = left ? Slot.MidfielderLeft | Slot.AttackingMidfielderLeft | Slot.AttackerLeft
                            : Slot.MidfielderRight | Slot.AttackingMidfielderRight | Slot.AttackerRight;
        var opposite = left ? Slot.DefenderRight | Slot.WingBackRight : Slot.DefenderLeft | Slot.WingBackLeft;
        Point? wing = null, mid = null;
        InPossessionRole wingRole = default;
        double pivot = double.NegativeInfinity;
        int centreBacks = 0, carrier = -1, near = -1;
        bool contested = false;
        bool high = false, found = false;
        for (int i = 0; i < count; i++)
        {
            var other = ReadIntPtr(team, 0x140 + i * IntPtr.Size);
            if (other == IntPtr.Zero || ReadByte(other, 0x23dd) >= 128 || ReadIntPtr(other, 0x288) != team)
                continue;
            if (++playing > 11) return false;
            if (other == holder) carrier = i;
            // During a pass the context can have no active carrier.
            // Only count a reception when one teammate is within reach.
            var at = new Point(ReadFloat(other, 0x140) * f.Direction, ReadFloat(other, 0x144) * f.Direction);
            if (f.Attack && at.Distance(f.Ball) <= 1.5)
            {
                contested |= near >= 0;
                near = i;
            }
            if (other == player) { found = true; continue; }
            var pos = (Slot)ReadInt32(other, 0x1268);
            if (!(Math.Abs(at.Across) <= f.HalfWidth && Math.Abs(at.Depth) <= f.HalfLength)) continue;
            if (recorded < teammates.Length) teammates[recorded++] = at;
            if ((pos & Slot.DefensiveMidfielderCentre) != 0) pivot = Math.Max(pivot, at.Depth);
            if ((pos & Slot.DefenderCentre) != 0 && at.Depth < f.Ball.Depth) centreBacks++;
            if ((pos & opposite) != 0 && at.Depth > f.HalfLength / 3) high = true;
            double across = at.Across * (left ? -1 : 1);
            if (across < f.HalfWidth / 5 || across >= f.HalfWidth * .6) continue;
            if ((pos & wingMask) != 0 && (!wing.HasValue || wing.Value.Depth < at.Depth))
            {
                wing = at;
                wingRole = (InPossessionRole)((ulong)ReadInt64(other, 0x12a8) & ~Fm27TrialRole.DutyMask);
            }
            if ((pos & (Slot.MidfielderCentre | Slot.AttackingMidfielderCentre)) != 0 &&
                (!mid.HasValue || mid.Value.Depth < at.Depth)) mid = at;
        }
        if (carrier < 0 && !contested && near >= 0)
        {
            carrier = near;
            f = f with { OnBall = ReadIntPtr(team, 0x140 + near * IntPtr.Size) == player };
        }
        f = f with { Carrier = carrier, HasPivot = double.IsFinite(pivot), Pivot = double.IsFinite(pivot) ? pivot : 0,
            Wing = wing, WingRole = wingRole, Midfield = mid, OtherHigh = high, ThreeBehind = centreBacks >= 3 };
        return found;
    }
}
