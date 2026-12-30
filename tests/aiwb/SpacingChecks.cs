using AdvancedInvertedWingBack;
using AiwbTrace;
using Slot = PlayingDataFlags.PositionMask;
using static System.Runtime.InteropServices.Marshal;

internal static class SpacingChecks
{
    public static void Run(Action<bool, string> check)
    {
        var bytes = new byte[0xd000];
        var team = AllocHGlobal(bytes.Length);
        try
        {
            foreach (var slot in new[] { Slot.DefenderLeft, Slot.DefenderRight, Slot.WingBackLeft, Slot.WingBackRight })
            foreach (int direction in new[] { 1, -1 })
            {
                Copy(bytes, 0, team, bytes.Length);
                bool left = slot is Slot.DefenderLeft or Slot.WingBackLeft;
                var channel = left ? Slot.LeftSidedPosition : Slot.RightSidedPosition;
                var wide = left ? Slot.AttackingMidfielderLeft : Slot.AttackingMidfielderRight;
                var pivot = channel | Slot.DefensiveMidfielderCentre;
                var middle = channel | Slot.MidfielderCentre;
                var pocket = channel | Slot.AttackingMidfielderCentre;
                void Set(int index, Slot position, float across, float depth)
                {
                    var player = team + 0x1000 + index * 0x3000;
                    WriteIntPtr(team, 0x140 + index * 8, player);
                    WriteIntPtr(player, 0x288, team);
                    WriteInt32(player, 0x1268, (int)position);
                    WriteInt32(player, 0x140, BitConverter.SingleToInt32Bits(across * direction * (left ? -1 : 1)));
                    WriteInt32(player, 0x144, BitConverter.SingleToInt32Bits(depth * direction));
                }
                Slot At(float depth, float width = 34) => MatchSpacing.Resolve(team + 0x1000, team, slot, pivot,
                    Fm27TrialRole.Advance(slot, pivot, depth, 52.5f), direction, width, 52.5f);
                WriteByte(team, 0x746, 4);
                Set(0, slot, 22, 5);
                Set(1, wide, 25, 24);
                Set(2, middle, 12, 6);
                Set(3, pivot, 3, 4);
                var sample = new PlayInput(123, slot, direction, 34, 52.5f, true, pivot, default,
                    new Point(left ? -25 : 25, 24), default, -1, false, 0, null, default, null, false, false, false);
                check(MatchSpacing.ReadShape(team + 0x1000, team, 0, ref sample) && sample.Carrier == 1,
                    "One teammate near the loose ball");
                check(sample.HasPivot && sample.Pivot == 4, "Measure the defensive midfielder");
                Set(3, pivot, 3, 0);
                check(MatchSpacing.ReadShape(team + 0x1000, team, 0, ref sample) &&
                    sample.HasPivot && sample.Pivot == 0, "Pivot on halfway");
                Set(3, Slot.DefenderCentre, 3, 0);
                check(MatchSpacing.ReadShape(team + 0x1000, team, 0, ref sample) &&
                    !sample.HasPivot, "Do not report the halfway fallback as a measured pivot");
                Set(3, pivot, 3, 4);
                Set(2, middle, 25, 25);
                check(MatchSpacing.ReadShape(team + 0x1000, team, 0, ref sample) && sample.Carrier == -1,
                    "No inferred pass when two teammates are near");
                check(MatchSpacing.ReadShape(team + 0x1000, team, team + 0x7000, ref sample) && sample.Carrier == 2,
                    "Explicit holder wins");
                Set(2, middle, 12, 6);
                check(At(0) == middle && At(25) == pocket, "Width held and midfielder dropped");
                Set(1, wide, 13, 24);
                WriteByte(team, 0x746, 20);
                check(At(0) == middle, "Squad with substitute slots");
                WriteByte(team, 0x746, 4);
                check(At(0) == middle && At(25) == middle, "Winger cuts in");
                check(At(25, float.NaN) == pocket, "Unknown pitch width");
                Set(1, wide, -13, 24);
                check(At(25) == pocket, "Winger on opposite flank");
                Set(2, middle, 13, 7);
                check(At(25) == pocket, "Midfielder at three metre threshold");
                Set(2, pocket, 13, 22);
                check(At(25) == pocket && At(0) == middle, "Run beyond a dropping midfielder");
                Set(2, pocket, 13, 33);
                check(At(25) == middle && At(0) == middle, "Stagger behind high midfielder");
                Set(1, wide, 13, 22);
                check(At(25) == middle, "Yield when both teammates enter the channel");
                WriteByte(team + 0x4000, 0x23dd, 255);
                check(At(25) == middle, "Ignore inactive winger");
                WriteIntPtr(team + 0x7000, 0x288, team + 8);
                check(At(25) == pocket, "Ignore opposing midfielder");
                Set(2, middle, 13, float.NaN);
                check(At(25) == pocket, "Missing depth");
                Set(2, middle, 13, 25);
                WriteByte(team, 0x746, 255);
                check(At(25) == pocket, "Invalid active count");
                WriteByte(team, 0x746, 4);
                WriteInt32(team, 0x730, 1);
                check(At(25) == pocket, "Skip spacing when defending");
            }
        }
        finally { FreeHGlobal(team); }
    }
}
