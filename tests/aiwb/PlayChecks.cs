using AdvancedInvertedWingBack;
using AiwbTrace;
using Slot = PlayingDataFlags.PositionMask;

internal static class PlayChecks
{
    public static void Run(Action<bool, string> check)
    {
        for (int bit = 0; bit < 64; bit++)
        {
            ulong flag = 1UL << bit;
            check(Fm27TrialRole.IsMatchRole(Fm27TrialRole.Key | flag) ==
                (bit is 21 or 22 or 23 or 25 or 26 or 34 or 58), $"Full-width duty {bit}");
        }
        check(!Fm27TrialRole.IsMatchRole(0x400004), "Keep original FB with duty");
        foreach (var slot in new[] { Slot.DefenderRight, Slot.DefenderLeft, Slot.WingBackLeft, Slot.WingBackRight })
        foreach (int d in new[] { 1, -1 })
        {
            int sign = slot is Slot.DefenderLeft or Slot.WingBackLeft ? -1 : 1;
            var pivot = (sign < 0 ? Slot.LeftSidedPosition : Slot.RightSidedPosition) | Slot.DefensiveMidfielderCentre;
            var stock = new MatchVector { Tail = ulong.MaxValue }.With(24 * d * sign, -10 * d);
            var data = new PlayInput(100, slot, d, 34, 52.5f, true, pivot, new Point(sign*15, 3),
                new Point(0, 2), stock, 1, false, 5, null, default, null, false, false, false);
            var calls = new MatchDecisions();
            void Expect(PlayInput frame, Movement movement, double? x = null, double? y = null, int id = 1)
            {
                var result = calls.Apply(id, frame, out var action, out _);
                check(action == movement && result.Tail == stock.Tail && (x.HasValue
                    ? Math.Abs(result.Across - sign * d * x.Value) < .001 && Math.Abs(result.Depth - d * y!.Value) < .001
                    : result.Coordinates == stock.Coordinates), $"Live target adapter {movement}: {action} {slot} {d}");
            }
            Expect(data with { Native = Slot.None }, Movement.HoldWidth);
            Expect(data with { Ball = new(0, -18) }, Movement.HoldWidth);
            Expect(data, Movement.Underlap, 13.6, 15);
            Expect(data with { Native = Slot.None, Tick = 101, Ball = new(0, 24) }, Movement.OfferInPocket, 13.6, 34.5);
            Expect(data with { Native = Slot.None, Tick = 102, Ball = new(0, -18) }, Movement.HoldWidth);
            Expect(data with { Native = Slot.None, Tick = 103 }, Movement.HoldWidth);
            Expect(data, Movement.Underlap, 13.6, 15, id: 5);
            Expect(data with { Tick = 101, Blocked = true }, Movement.HoldWidth, id: 5);
            Expect(data with { Tick = 102, Native = Slot.None }, Movement.HoldWidth, id: 5);
            Expect(data with { OnBall = true }, Movement.Underlap);
            Expect(data with { Wing = new(sign*12, 18) }, Movement.WaitBehindWinger, 13.6, 12);
            Expect(data with { Midfield = new(sign*11, 22) }, Movement.Recycle, 13.6, 15);
            var final = data with { Tick = 104, Ball = new(-sign*26, 36) };
            Expect(final, Movement.OfferInPocket, 13.6, 34.5);
            final = final with { Player = new(sign*14, 33), OtherHigh = true };
            Expect(final, Movement.OfferInPocket, 13.6, 34.5);
            Expect(final with { Tick = 107 }, Movement.OfferInPocket, 13.6, 34.5);
            Expect(final with { Tick = 108 }, Movement.FarPostRun, 3.66, 47);
            Expect(final with { Tick = 109, Ball = new(sign*26, 36), ThreeBehind = true }, Movement.CutbackRun, 10, 41.5);
            Expect(final with { Tick = 110, Carrier = -1 }, Movement.OfferInPocket, 13.6, 34.5);
            var loss = data with { Tick = 111, Attack = false, Ball = new(sign*11, 4), Carrier = -1 };
            Expect(loss, Movement.CounterPress, 10, 4);
            Expect(loss with { Tick = 122 }, Movement.CounterPress, 10, 4);
            Expect(loss with { Tick = 123 }, Movement.RecoverDiagonally);
            Expect(data with { Tick = 124 }, Movement.HoldWidth);
            Expect(data with { Tick = 125, Carrier = -1 }, Movement.HoldWidth);
            Expect(data with { Tick = 126, Carrier = 2 }, Movement.Underlap, 13.6, 15);
            Expect(loss with { Tick = 127 }, Movement.CounterPress, 10, 4);
            Expect(loss with { Tick = 128, Ball = new(-sign*11, 4) }, Movement.RecoverDiagonally);
            Expect(loss with { Tick = 129 }, Movement.RecoverDiagonally);
            Expect(data, Movement.Underlap, 13.6, 15, id: 6);
            Expect(loss, Movement.CounterPress, 10, 4, id: 6);
            var moving = loss with { Tick = 114, Ball = new(sign*3, 4), Player = new(sign*10, 4) };
            Expect(moving, Movement.CounterPress, 2, 4, id: 6);
            Expect(moving with { Tick = 118, Ball = new(-sign*7, 4), Player = new(sign*4, 4) },
                Movement.RecoverDiagonally, id: 6);
            Expect(moving with { Tick = 119 }, Movement.RecoverDiagonally, id: 6);
            Expect(loss, Movement.FollowDefensiveShape, id: 2);
            Expect(loss, Movement.FollowDefensiveShape);
            Expect(data with { Tick = 250 }, Movement.Underlap, 13.6, 15);
            Expect(data with { Ball = new(double.NaN, 2) }, Movement.FollowDefensiveShape);
            Expect(data with { Direction = 0 }, Movement.FollowDefensiveShape);
            Expect(data with { Slot = Slot.DefenderCentre }, Movement.FollowDefensiveShape);
            MovementSample? Read(int tick, int id = 3, bool onBall = false)
            {
                calls.Apply(id, data with { Tick = tick, OnBall = onBall }, out _, out var sample);
                return sample;
            }
            check(Read(100) == null && Read(107) == null, "No early movement evidence");
            check(Read(108, id: 4) == null, "Separate players");
            var observed = Read(108);
            check(observed is { Tick: 100, Action: Movement.Underlap } prior &&
                prior.Start == data.Player && prior.Requested == new Point(sign * (double)13.6f, 15),
                "Report original target even when player has not moved");
            check(Read(121) == null && Read(110) == null, "Skip stale and backwards samples");
            check(Read(118, onBall: true) != null && Read(126) == null, "No target sample for stock decisions");
        }
    }
}
