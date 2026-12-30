using AdvancedInvertedWingBack;
using AiwbTrace;
using Slot = PlayingDataFlags.PositionMask;
using static System.Runtime.InteropServices.Marshal;

internal static class RotationChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var team = AllocHGlobal(0xd000);
        const ulong key = Fm27TrialRole.Key;
        const ulong selected = key | 0x200000;
        var before = new ulong[11];
        try
        {
            foreach (var slot in new[] { Slot.DefenderRight, Slot.DefenderLeft, Slot.WingBackLeft, Slot.WingBackRight })
            {
                bool right = slot is Slot.DefenderRight or Slot.WingBackRight;
                int side = right ? -1 : 1;
                long fallback = slot is Slot.DefenderRight or Slot.DefenderLeft ? 4 : 8;
                Copy(new byte[0xd000], 0, team, 0xd000);
                WriteInt32(team, (int)slot);
                WriteInt64(team, 64, (long)selected);
                check(TacticValidation.SelectedBacks(team) == slot, "Change Formation captures the selected flank");
                WriteInt32(team, (int)Slot.DefenderCentre);
                WriteInt32(team, 72, (int)slot);
                WriteInt64(team, 72 + 64, fallback | 0x400000L);
                check(TacticValidation.DefaultBack(team, slot) == team + 72, "Default back moved to a new row");
                check(TacticValidation.SelectedBacks(team) == Slot.None, "No carry from another tactic");
                WriteInt64(team, 72 + 64, 1L << 55);
                check(TacticValidation.DefaultBack(team, slot) == 0, "Keep a specific role");
                WriteInt32(team, (int)slot);
                WriteInt64(team, 72 + 64, fallback);
                check(TacticValidation.DefaultBack(team, slot) == 0 && TacticValidation.SelectedBacks(team) == Slot.None,
                    "Reject duplicate back slots");
                Copy(new byte[0xd000], 0, team, 0xd000);
                for (int i = 0; i < 11; i++)
                {
                    var row = team + i * 72;
                    WriteInt32(row, (int)slot);
                    var records = team + 0x900;
                    ushort pos = slot switch { Slot.DefenderRight => 51, Slot.DefenderLeft => 55,
                        Slot.WingBackRight => 56, _ => 60 };
                    check(Fm27TrialRole.TryEncode(key, pos, out var packed), "Save tactic");
                    WriteInt16(records, i * 2, (short)packed);
                    WriteInt64(row, 64, 0x200000);
                    TacticValidation.RestorePacked(team, records);
                    check((ulong)ReadInt64(row, 64) == key, "Load tactic");
                    WriteInt64(row, 64, fallback);
                    TacticValidation.RestorePacked(team, records);
                    check(ReadInt64(row, 64) == fallback, "Do not replace a real role");
                    WriteInt16(records, i * 2, (short)(packed | 0x2000));
                    WriteInt64(row, 64, 0x200000);
                    TacticValidation.RestorePacked(team, records);
                    check(ReadInt64(row, 64) == 0x200000, "Exclude defensive record");
                    WriteInt64(row, 64, (long)selected);
                    check(TacticValidation.Selected(team, i), "Keep AIWB on revalidation");
                    TacticValidation.Capture(team, before);
                    WriteInt64(row, 64, (long)selected | fallback);
                    TacticValidation.RestoreNeighbours(team, before);
                    check((ulong)ReadInt64(row, 64) == selected, "Other position reset added a default");
                    WriteInt64(row, 64, fallback);
                    TacticValidation.RestoreNeighbours(team, before);
                    check(!TacticValidation.Selected(team, i) && ReadInt64(row, 64) == fallback, "Allow deliberate role change");
                    WriteInt32(row, (int)Slot.DefenderCentre);
                    WriteInt64(row, 64, (long)selected);
                    check(!TacticValidation.Selected(team, i), "Reject ineligible slot");
                }

                bool Preview(double ball, out Point target) => MidfieldRotation.TryGet(slot, 75, 100.58,
                    ball, new(0, 17), new Point[] { new(0, 27), new(31, 17), new(-31, 17) }, true, out target);
                check(!Preview(-33, out _), "Deep preview");
                foreach (int depth in new[] { 0, 33 })
                    check(Preview(depth, out var aim) && aim == new Point(15 * side, 17), "Opposite preview half-space");
                // 4-2-3-1 DM Wide. The two pivots and wide attackers stay
                // in place as the AP and inverting back split the lanes.
                Point[] shape = { new(0, -46), new(-10, -12), new(10, -12), new(side * 27, 2),
                    new(-6, 4), new(6, 5), new(-31, 14), new(31, 14), new(0, 23), new(0, 13) };
                check(MidfieldRotation.TryGet(slot, 75, 100.58, 0, shape[9], shape.AsSpan(0, 9), true, out var ap)
                    && ap == new Point(side * 15, 13), "4-2-3-1 AP balances the opposite back");
                shape[9] = ap;
                check(PreviewTarget.TryGet(key, slot, false, 75, 100.58, 0, new(-side * 15, 12.47), 5,
                    out var aiwb, shape) && aiwb.Across == -ap.Across && aiwb.Depth > 5,
                    "4-2-3-1 AIWB stays ahead of both DMs in its own lane");
                var crowd = new Point[] { new(side * 15, 17) };
                check(!MidfieldRotation.TryGet(slot, 75, 100.58, 0, new(0, 17), crowd, true, out var held) &&
                    held.Across == 0, "Keep FM target when the preview lane is full");
                foreach (var central in new[] { Slot.MidfielderCentre, Slot.AttackingMidfielderCentre })
                foreach (int dir in new[] { 1, -1 })
                {
                    Copy(new byte[0xd000], 0, team, 0xd000);
                    var back = team + 0x1000;
                    var cm = team + 0x4000;
                    var extra = team + 0x7000;
                    WriteByte(team, 0x746, 3);
                    int n = 0;
                    foreach (var p in new[] { back, cm, extra })
                    {
                        WriteIntPtr(team, 0x140 + n++ * 8, p);
                        WriteIntPtr(p, 0x288, team);
                    }
                    WriteInt32(back, 0x1268, (int)slot);
                    WriteInt64(back, 0x12a8, (long)selected);
                    WriteInt32(back, 0x22c8, Fm27TrialRole.MatchId);
                    WriteInt32(cm, 0x1268, (int)central);
                    var stock = new MatchVector { Tail = 123 }.With(0, 17 * dir);
                    MatchVector At(int depth, bool carrier = false) => MidfieldRotation.Match(cm, team,
                        carrier ? cm : extra, dir, 34, 52.5f, new(7, depth), stock);
                    foreach (int depth in new[] { 0, 28 })
                    {
                        var aim = At(depth);
                        check(aim.Across == 13.6f * dir * side && aim.Depth == stock.Depth && aim.Tail == stock.Tail,
                            "Match rotation, role depth and height");
                    }
                    check(At(-25).Across == 0 && At(0, true).Across == 0, "Deep or on ball");
                    WriteInt32(extra, 0x1268, (int)Slot.AttackingMidfielderLeft);
                    check(At(0).Across != 0, "Wide attacker leaves central rotation available");
                    WriteInt32(extra, 0x1268, (int)Slot.AttackingMidfielderCentre);
                    check(At(0).Across == 0, "Second central attacker");
                    WriteInt32(cm, 0x1268, (int)(central | Slot.RightSidedPosition));
                    WriteInt32(extra, 0x1268, (int)Slot.DefensiveMidfielderCentre);
                    check(At(0).Across == 0, "Offset midfielder stays in assigned lane");
                    WriteInt32(cm, 0x1268, (int)central);
                    WriteInt32(extra, 0x1268, (int)(Slot.MidfielderCentre | Slot.LeftSidedPosition));
                    check(At(0).Across == 0, "Existing midfield pair");
                    WriteInt32(extra, 0x1268, (int)(right ? Slot.DefenderLeft : Slot.DefenderRight));
                    WriteInt64(extra, 0x12a8, (long)selected);
                    WriteInt32(extra, 0x22c8, Fm27TrialRole.MatchId);
                    check(At(0).Across == 0, "Two AIWBs");
                    WriteByte(extra, 0x23dd, 255);
                    check(At(0).Across != 0, "Ignore inactive player");
                    WriteInt64(back, 0x12a8, fallback);
                    check(At(0).Across == 0, "No AIWB after tactic switch");
                }
            }
        }
        finally { FreeHGlobal(team); }
    }
}
