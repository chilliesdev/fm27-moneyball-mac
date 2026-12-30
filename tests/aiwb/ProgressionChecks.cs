using AdvancedInvertedWingBack;
using AiwbTrace;
using Slot = PlayingDataFlags.PositionMask;

internal static class ProgressionChecks
{
    // Calibrate to the supplied 636 x 926 tactics board. A six metre
    // stagger clears the role badge and the player name at this scale.
    const double Width = 75, Length = 100.58;
    static bool Overlap(Point a, Point b) =>
        Math.Abs(a.Across - b.Across) < 12 && Math.Abs(a.Depth - b.Depth) < 6;

    public static void Run(Action<bool, string> check)
    {
        foreach (var slot in new[] {Slot.DefenderLeft, Slot.DefenderRight, Slot.WingBackLeft, Slot.WingBackRight})
        {
            int sign = slot is Slot.DefenderLeft or Slot.WingBackLeft ? -1 : 1;
            var side = sign < 0 ? Slot.LeftSidedPosition : Slot.RightSidedPosition;
            Point P(double across, double depth) => new(sign * across, depth);
            var mpm = P(9, 10.9);
            var others = new[] { mpm, P(0, 3.4), P(31, 15), P(-19, 18), P(-15, 3.6) };
            check(Overlap(P(15, 9.4), mpm), "Reproduce old MPM overlap");
            check(PreviewTarget.TryGet(Fm27TrialRole.Key, slot, false, Width, Length, 0, P(9.5, 3.65),
                3.4, out var target, others) && target.Depth > mpm.Depth && !others.Any(p => Overlap(target,p)),
                "Stagger beyond MPM without colliding with a second player");
            foreach (int dir in new[] { 1, -1 })
            {
                var stock = new MatchVector { Tail = 123 }.With(sign * dir * 29.37f, dir * 8.96f);
                // Recreate slot 4 tick 524. Midfielder depth is inferred from
                // the previous recycle target. Lateral position is synthetic.
                var mid = P(11, 4.05);
                var input = new PlayInput(524, slot, dir, 34, 52.5f, true, side | Slot.DefensiveMidfielderCentre,
                    P(14.98, 1.52), P(28.96, 15.27), stock, 2, false, .48, null, default, mid, false, false, false);
                var decisions = new MatchDecisions();
                var v = decisions.Apply(0, input, out var move, out _, new[] { mid });
                check(move == Movement.Underlap && v.Depth * dir > 20 && v.Across * sign * dir is > 7 and < 20,
                    "Advance beyond dropping MPM on the correct side");
                // Hull v Newcastle, right back at tick 1520. After 2.5 s he
                // was still 21.27 m wide. Replay the start on either flank.
                var wide = input with { Tick = 1520, Player = P(24.43, -22.43), Ball = P(0, 4.12),
                    Pivot = -13.13, Midfield = null };
                v = decisions.Apply(2, wide, out move, out _);
                check(move == Movement.Underlap && v.Across * sign * dir is > 6.8f and < 11 &&
                    Math.Abs(v.Depth * dir - 10.12) < .001, "Steeper diagonal without losing forward depth");
                var busy = P(10, 11);
                v = decisions.Apply(3, wide, out _, out _, new[] { busy });
                check(new Point(dir * v.Across, dir * v.Depth).Distance(busy) >= 3.999,
                    "Entry angle still respects a crowded lane");
                v = decisions.Apply(2, wide with { Tick = 1536, Player = P(19.07, 1.43),
                    Ball = P(0, 4.03), Pivot = 1.29 }, out _, out _);
                check(Math.Abs(v.Across * sign * dir - 13.6) < .001, "Centre the run once inside");
                for (int tick = 0; tick < 36; tick++)
                {
                    // Sweep each metre from the deep third to the final third.
                    double y = tick - 17.5;
                    var frame = input with { Tick = 600 + tick, Ball = new(0, y), Pivot = y - 8 };
                    var pair = new[] { P(13.6, Math.Max(8, y+6)), P(8.5, y+12) };
                    v = decisions.Apply(1, frame with { Midfield = pair[1] }, out move, out _, pair);
                    Point aim = new(v.Across * dir, v.Depth * dir);
                    check(aim.Depth > frame.Pivot + 3.99 && aim.Across * sign is > 6.8 and < 20.4 &&
                        pair.All(p => aim.Distance(p) >= 3.99) && v.Tail == 123, $"Crowded channel {slot} {dir} {y}: {aim}");
                }
            }
        }
    }

    // Exercise real FM timing results from match_roles.py with synthetic
    // teammates. Check decisions only. No player movement is inferred.
    public static void NativeSweep()
    {
        var calls = new MatchDecisions();
        int rows = 0, checks = 0;
        while (Console.ReadLine() is string line)
        {
            string[] fields = line.Split(' ');
            var slot = (Slot)uint.Parse(fields[0]);
            int dir = int.Parse(fields[1]), tick = int.Parse(fields[2]);
            double ball = double.Parse(fields[3], System.Globalization.CultureInfo.InvariantCulture);
            var native = (Slot)uint.Parse(fields[4]);
            int sign = slot is Slot.DefenderLeft or Slot.WingBackLeft ? -1 : 1;
            Point P(double x, double y) => new(sign * x, y);
            var stock = new MatchVector { Tail = 123 }.With(27 * dir * sign, -21 * dir);
            double pivot = ball - 9;
            var input = new PlayInput(tick, slot, dir, 34, 52.5f, true, native, P(26,-21),
                P(2, ball), stock, 2, false, pivot, null, default, null, false, false, false);
            rows++;
            for (int shape = 0; shape < 4; shape++)
            {
                Point mid = P(13, shape switch { 0 => pivot, 1 => 32, 2 => ball + 7, _ => pivot + 2 });
                Point wing = P(shape == 3 ? 14 : 29, 21);
                var frame = input with { Midfield = mid, Wing = wing };
                var result = calls.Apply(shape, frame, out var move, out _, new[] { mid, wing, P(1,pivot) });
                var aim = new Point(dir * result.Across, dir * result.Depth);
                bool ok = ball < -17.5 ? result.Coordinates == stock.Coordinates :
                    aim.Across * sign is > 6.8 and < 20.4 && aim.Depth > pivot &&
                    aim.Distance(mid) >= 3.99 && aim.Distance(wing) >= 3.99;
                if (!ok || result.Tail != 123)
                    throw new Exception($"Native sweep {line}, shape {shape}, {move}, {aim}");
                checks++;
            }
        }
        if (rows != 648) throw new Exception("Incomplete FM progression input");
        Console.WriteLine($"PASS {rows} native phase inputs, {checks} simulated spacing decisions");
    }

    public static void Board(Action<bool,string> check, List<Point[]> tracks, string[] labels, string[] row)
    {
        for (int i = 0; i < 11; i++)
        {
            var slot = labels[i].Split('/')[0] switch
            {
                "DL" => Slot.DefenderLeft, "DR" => Slot.DefenderRight,
                "WBL" => Slot.WingBackLeft, "WBR" => Slot.WingBackRight,
                _ => Slot.None
            };
            if (slot == Slot.None) continue;
            for (int zone = 3; zone < 9; zone++)
            {
                var points = row.Skip(2).Select(n => tracks[int.Parse(n)][zone]).ToArray();
                var others = points.Where((_, j) => j != i).ToArray();
                var pivot = points.Where((_, j) => labels[j].StartsWith("DM")).Select(p => p.Depth).DefaultIfEmpty().Max();
                bool final = zone >= 6;
                int sign = slot is Slot.DefenderLeft or Slot.WingBackLeft ? -1 : 1;
                var old = new Point(sign * 15, final ? 32.29 : Math.Clamp(pivot + 6, 0, 29.29));
                Before += others.Any(p => Overlap(p, old)) ? 1 : 0;
                bool changed = PreviewTarget.TryGet(Fm27TrialRole.Key, slot, false, Width, Length,
                    final ? 33.19 : 0, points[i], pivot, out var result, others);
                After += others.Any(p => Overlap(p, result)) ? 1 : 0;
                Count++;
                check(changed && result.Across * sign is > 7.5 and < 22.5, "Stay in the correct channel");
                if (!final)
                {
                    // Replay the same recorded teammate geometry through the
                    // match adapter with a confirmed inversion in both directions.
                    var side = sign < 0 ? Slot.LeftSidedPosition : Slot.RightSidedPosition;
                    var channel = side | Slot.DefensiveMidfielderCentre;
                    string flank = sign < 0 ? "L" : "R";
                    Point? Highest(Func<string, bool> include) => points.Where((p, j) =>
                            j != i && include(labels[j].Split('/')[0]) && p.Across * sign is >= 7.5 and < 22.5)
                        .OrderByDescending(p => p.Depth).Cast<Point?>().FirstOrDefault();
                    var wing = Highest(pos => pos == "M" + flank || pos == "AM" + flank);
                    var mid = Highest(pos => pos.StartsWith("MC") || pos.StartsWith("AMC"));
                    foreach (int dir in new[] {1, -1})
                    {
                        var stock = new MatchVector().With((float)points[i].Across * dir, (float)points[i].Depth * dir);
                        var input = new PlayInput(2000, slot, dir, 37.5f, 50.29f, true, channel, points[i],
                            new((zone - 4) * Width * .33, 0), stock, 1, false, pivot, wing, default, mid, false, false, false);
                        var v = new MatchDecisions().Apply(0, input, out var action, out _, others);
                        var aim = new Point(v.Across * dir, v.Depth * dir);
                        if (others.Any(p => aim.Distance(p) < 3.999)) Conflicts++;
                        Decisions++;
                        check(action is Movement.Recycle or Movement.WaitBehindWinger or Movement.Underlap &&
                            aim.Across * sign is > 7.5 and < 22.5, "Recorded progression stays inside");
                    }
                }
                if (!final && labels[i].EndsWith("/PWB"))
                {
                    Pwb++;
                    if (result.Depth > points[i].Depth) Higher++;
                }
            }
        }
    }

    static int Count, Before, After, Higher, Pwb, Conflicts, Decisions;
    public static void Report(Action<bool,string> check)
    {
        Console.WriteLine($"Recorded preview replacements: {Count}, overlaps {Before} -> {After}, higher than PWB {Higher}/{Pwb}");
        Console.WriteLine($"Recorded middle-third simulations: {Decisions}, targets within 4 m of a teammate: {Conflicts}");
        check(Decisions == Count && Conflicts == 0, "Live target spacing with recorded teammates");
        check(Count > 1000 && Before > 0 && After == 0 && Pwb > 0 && Higher == Pwb, "Recorded spacing and PWB comparison");
    }
}
